using NineToOne.Accounts.Oidc;
using NineToOne.Accounts.Remote;
namespace NineToOne.Accounts.Native;

public sealed record NativeCakeAccountSnapshot(Guid AccountId,Guid SessionId,string DisplayName,DateTimeOffset ExpiresAt);
public interface INativeCakeAccountSession:IAsyncDisposable
{
 bool IsAvailable{get;}
 Task<NativeCakeAccountSnapshot> SignInAsync(CancellationToken ct);
 Task<ApiResult<RemoteCurrent>> CurrentAsync(CancellationToken ct);
 Task<ApiResult<RemoteProfile>> ProfileAsync(CancellationToken ct);
 Task<ApiResult<RemoteSession[]>> SessionsAsync(CancellationToken ct);
 Task<ApiResult<RemoteMutationAcknowledgement>> SignOutAsync(CancellationToken ct);
 bool TryGetCurrentSnapshot(out NativeCakeAccountSnapshot? snapshot);
 Task<ApiResult<RemoteMutationAcknowledgement>> RevokeSessionAsync(Guid selectedSessionId,CancellationToken ct);
 Task<ApiResult<RemoteMutationAcknowledgement>> RevokeOtherSessionsAsync(CancellationToken ct);
 Task CloseAndDrainAsync();
}
// Optional account client, never a local credential/code issuer or Home principal source.
// Await close from the independent UI owner, not inside an operation that close encompasses.
public sealed class NativeCakeAccountSession:INativeCakeAccountSession
{
 private readonly object sync=new();private readonly CancellationTokenSource stop=new();
 private readonly List<Work> issued=[];private readonly List<Exception> cleanupErrors=[];
 private readonly TimeProvider clock;private readonly NativeCakeBrowserFlow? flow;private readonly WorkerAccountApiClient? api;
  private readonly BoundedIssuerKeysSource? keys;private readonly HttpClient? http;
  private readonly INativeCakeAccessCredentialSource? access;
  private readonly Uri? accessOrigin;
 // A retained credential can authorise a retry. Only a successful current-account
 // check lets the UI show a connected account or operate on its other sessions.
 private NativeCakeCredential? credential;
 private NativeCakeAccountSnapshot? observation;
 private Work? signing;
 private long generation;
 private bool closing;
 private Task? close;private readonly InvalidOperationException capacityRefusal=new("Native account operation fault custody is full; close this owner");private bool capacitySealed;
 public bool IsAvailable { get { lock(sync) return !closing && flow is not null; } }
 public NativeCakeAccountSession(NativeCakeClientOptions? supplied,INativeCakeAccessCredentialSource? originalAccess=null)
 {
   clock=TimeProvider.System;if(supplied is null||originalAccess is null)return;var o=supplied.Capture();
   access=originalAccess;accessOrigin=o.AccountApiOrigin;
  keys=new(new(new Uri(o.Issuer),o.DiscoveryUri,o.JwksUri,65536,TimeSpan.FromMinutes(1),TimeSpan.FromSeconds(15)),clock,new NativeCakeAccessHandler(o.AccountApiOrigin,originalAccess));
  var reader=new Ed25519IssuerReader(keys,clock);
  // Genuine current server has sid/live-session checks and no auth_revision producer.
  // This opt-in is ONLY an API observation; default consumer/Home contracts stay strict.
  var policy=new TokenPolicy(o.Issuer,o.ApiResource,TokenPurpose.ApiAccessToken,null,NativeCakeClientOptions.Scopes.Where(x=>x.StartsWith("cake:",StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal),new HashSet<string>{"EdDSA"});
  api=new(o.AccountApiOrigin,new OidcResourceConsumer(reader,requireAuthenticationRevision:false),policy,clock,new NativeCakeAccessHandler(o.AccountApiOrigin,originalAccess));
  http=new(new NativeCakeAccessHandler(o.AccountApiOrigin,originalAccess)){Timeout=TimeSpan.FromSeconds(15)};
  flow=new(o,reader,api,http,new SystemNativeCakeBrowserRequestSource(),clock);
 }
 internal NativeCakeAccountSession(NativeCakeBrowserFlow originalFlow,WorkerAccountApiClient originalApi,TimeProvider time)
 {flow=originalFlow;api=originalApi;clock=time;}
 public Task<NativeCakeAccountSnapshot> SignInAsync(CancellationToken ct)
 {
  lock(sync)
  {
   DemandAdmission();
   ct.ThrowIfCancellationRequested();
   var originalFlow=flow ?? throw new InvalidOperationException("Native CAKE client is not configured");
   if(signing is not null) throw new InvalidOperationException("Sign-in is already pending");
   RetireCredential();
   var original=generation;
   return Issue(async token=>
   {
    // Interactive Access login precedes the short HTTP transport timeouts. It is
    // still owned by this original session operation and cancelled on retirement.
    using var interactive=CancellationTokenSource.CreateLinkedTokenSource(token);
    interactive.CancelAfter(TimeSpan.FromMinutes(5));
    if(access is not null && accessOrigin is not null)
     await access.AcquireForRequestAsync(accessOrigin,interactive.Token).ConfigureAwait(false);
    var obtained=await originalFlow.RunAsync(original,()=>CurrentGeneration(original),interactive.Token).ConfigureAwait(false);
    lock(sync)
    {
     interactive.Token.ThrowIfCancellationRequested();
     if(!CurrentGeneration(original)) throw new OperationCanceledException("Account context retired",token);
     if(obtained.ExpiresAt<=clock.GetUtcNow()) throw new IOException("Account session expired during sign-in.");
     credential=obtained;
     observation=new(obtained.AccountId,obtained.SessionId,obtained.DisplayName,obtained.ExpiresAt);
     return observation;
    }
   },ct,signIn:true);
  }
 }
 public Task<ApiResult<RemoteCurrent>> CurrentAsync(CancellationToken ct)
  =>ReadAsync<RemoteCurrent>((a,c,admit,t)=>a.CurrentForHostAsync(c.AccessToken,admit,t),ct,checkCurrent:true);
 public Task<ApiResult<RemoteProfile>> ProfileAsync(CancellationToken ct)
  =>ReadAsync<RemoteProfile>((a,c,admit,t)=>a.ProfileForHostAsync(c.AccessToken,admit,t),ct);
 public Task<ApiResult<RemoteSession[]>> SessionsAsync(CancellationToken ct)
  =>ReadAsync<RemoteSession[]>((a,c,admit,t)=>a.SessionsForHostAsync(c.AccessToken,admit,t),ct);

 private Task<ApiResult<T>> ReadAsync<T>(
  Func<WorkerAccountApiClient,NativeCakeCredential,Func<bool>,CancellationToken,Task<ApiResult<T>>> body,
  CancellationToken ct,bool checkCurrent=false)
 {
  lock(sync)
  {
   DemandAdmission();
   ct.ThrowIfCancellationRequested();
   var original=credential;
   var originalApi=api;
   if(originalApi is null) return Task.FromResult(new ApiResult<T>(default,ApiFailure.Unavailable));
   if(original is null || !CurrentCredential(original)) return Task.FromResult(new ApiResult<T>(default,ApiFailure.InvalidToken));
   var readGeneration=generation;
   bool Admit() { lock(sync) return CurrentCredential(original) && generation==readGeneration
    && (checkCurrent || observation is not null); }
   return Issue<ApiResult<T>>(async token=>
   {
    if(!Admit()) return new(default,ApiFailure.Unavailable);
    var result=await NativeCakeErrors.Await(body(originalApi,original,Admit,token)).ConfigureAwait(false);
    token.ThrowIfCancellationRequested();
    lock(sync)
    {
     if(!CurrentCredential(original)) return new(default,ApiFailure.InvalidToken);
     // The Worker lists all active sessions of this account, including ours.
     if(result.Value is RemoteSession[] sessions && !sessions.Any(item=>item.SessionID==original.SessionId))
      result=new(default,ApiFailure.InvalidResponse);
     if(result.Failure==ApiFailure.InvalidToken) RetireCredential();
     // An older in-flight success must not restore the account after a failed
     // check. A fresh CurrentAsync can still retry with the original credential.
     else if(readGeneration!=generation) return new(default,ApiFailure.Unavailable);
     else if(result.Failure!=ApiFailure.None) { observation=null; generation++; }
     else if(result.Value is RemoteCurrent current)
      observation=new(current.AccountID,original.SessionId,current.DisplayName,original.ExpiresAt);
     else if(observation is null) return new(default,ApiFailure.Unavailable);
     return result;
    }
   },ct);
  }
 }
 public Task<ApiResult<RemoteMutationAcknowledgement>> SignOutAsync(CancellationToken ct)
 {
  lock(sync)
  {
   DemandAdmission();
   ct.ThrowIfCancellationRequested();
   var original=credential;
   var originalApi=api;
   RetireCredential();
   if(originalApi is null) return Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.Unavailable));
   if(original is null || original.ExpiresAt<=clock.GetUtcNow())
    return Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.InvalidToken));
   return Issue(token=>originalApi.SignOutAsync(original.AccessToken,token),ct); // memory revoked before I/O; actual server acknowledgement retained.
  }
 }
 public bool TryGetCurrentSnapshot(out NativeCakeAccountSnapshot? snapshot)
 {
  lock(sync)
  {
   var original=credential;
   snapshot=original is not null && CurrentCredential(original) ? observation : null;
   return snapshot is not null;
  }
 }
 public Task<ApiResult<RemoteMutationAcknowledgement>> RevokeSessionAsync(Guid selectedSessionId,CancellationToken ct)
  =>selectedSessionId==Guid.Empty?Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.InvalidInput)):
    RetireForMutationAsync((a,c,t)=>a.RevokeSessionAsync(c.AccessToken,selectedSessionId,t),ct);
 public Task<ApiResult<RemoteMutationAcknowledgement>> RevokeOtherSessionsAsync(CancellationToken ct)
  =>RetireForMutationAsync((a,c,t)=>a.RevokeOthersAsync(c.AccessToken,t),ct);
 private Task<ApiResult<RemoteMutationAcknowledgement>> RetireForMutationAsync(Func<WorkerAccountApiClient,NativeCakeCredential,CancellationToken,Task<ApiResult<RemoteMutationAcknowledgement>>> mutation,CancellationToken ct)
 {
  lock(sync)
  {
   DemandAdmission();ct.ThrowIfCancellationRequested();var original=credential;var originalApi=api;
   if(originalApi is null) return Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.Unavailable));
   if(original is null || !CurrentCredential(original)) return Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.InvalidToken));
   if(observation is null) return Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.Unavailable));
   RetireCredential(); // Private local context retires BEFORE actual canonical mutation I/O.
   return Issue(token=>mutation(originalApi,original,token),ct); // No automatic retry after unknown completion.
  }
 }
 // All credential changes are made under the original owner lock.
 private void RetireCredential() { credential=null; observation=null; generation++; }
 private bool CurrentGeneration(long original){lock(sync)return !closing&&generation==original;}
 private bool CurrentCredential(NativeCakeCredential original)
 {
  if(credential is {} current && clock.GetUtcNow()>=current.ExpiresAt) RetireCredential();
  return !closing && ReferenceEquals(credential,original);
 }
 private void DemandAdmission()
 {
  ObjectDisposedException.ThrowIf(closing,this);issued.RemoveAll(x=>x.Task?.IsCompletedSuccessfully==true);
  if(capacitySealed)throw capacityRefusal;if(issued.Count>=16){capacitySealed=true;throw capacityRefusal;}
 }
 private Task<T> Issue<T>(Func<CancellationToken,Task<T>> body,CancellationToken ct,bool signIn=false)
 {
  // Caller holds the SAME owner lock; publish before any cancellation/body callback.
  var record=new Work();var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var actual=RunIssueAsync(gate.Task,body,ct,record);record.Task=actual;issued.Add(record);
  if(signIn) signing=record;
  gate.SetResult();return actual;
 }
 private async Task<T> RunIssueAsync<T>(Task gate,Func<CancellationToken,Task<T>> body,CancellationToken caller,Work record)
 {
  await gate.ConfigureAwait(false);CancellationTokenSource? linked=null;List<Exception> errors=[];T result=default!;
  try{linked=CancellationTokenSource.CreateLinkedTokenSource(caller,stop.Token);linked.Token.ThrowIfCancellationRequested();result=await NativeCakeErrors.Await(body(linked.Token)).ConfigureAwait(false);}
  catch(Exception e){NativeCakeErrors.Add(errors,e);}
  finally{try{linked?.Dispose();}catch(Exception e){NativeCakeErrors.Add(errors,e);}}
  lock(sync)
  {
   // A caller can cancel before the issued body starts. Release admission here
   // so even that path allows a subsequent deliberate sign-in.
   if(ReferenceEquals(signing,record)) signing=null;
   record.Errors=errors.ToArray();
  }
  NativeCakeErrors.Throw(errors);return result;
 }
 public Task CloseAndDrainAsync()
 {
  lock(sync)
  {
   if(close is not null)return close;closing=true;RetireCredential();
   var originals=issued.ToArray();var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   close=CloseCoreAsync(gate.Task,originals);gate.SetResult();return close;
  }
 }
 public ValueTask DisposeAsync()=>new(CloseAndDrainAsync());
 private async Task CloseCoreAsync(Task gate,Work[] originals)
 {
  await gate.ConfigureAwait(false);List<Exception> errors=[];
  try{stop.Cancel();}catch(Exception e){NativeCakeErrors.Add(errors,e);}
  foreach(var original in originals)
  {
   if(original.Task is not {} actual)continue;
   try{await actual.ConfigureAwait(false);}catch(Exception e)
   {
    // Recorded original cancellation error is retained instead of a generated await wrapper.
    if(actual.IsFaulted)NativeCakeErrors.AddTask(errors,actual,e);
    else if(original.Errors.Length!=0){foreach(var own in original.Errors)NativeCakeErrors.Add(errors,own);}
    else NativeCakeErrors.Add(errors,e);
   }
  }
  foreach(var error in cleanupErrors)NativeCakeErrors.Add(errors,error);
  if(capacitySealed)NativeCakeErrors.Add(errors,capacityRefusal);
  try{http?.Dispose();}catch(Exception e){NativeCakeErrors.Add(errors,e);}
  try{api?.Dispose();}catch(Exception e){NativeCakeErrors.Add(errors,e);}
  try{keys?.Dispose();}catch(Exception e){NativeCakeErrors.Add(errors,e);}
  try{stop.Dispose();}catch(Exception e){NativeCakeErrors.Add(errors,e);}
  NativeCakeErrors.Throw(errors);
 }
 private sealed class Work {internal Task? Task;internal Exception[] Errors=[];}
}
