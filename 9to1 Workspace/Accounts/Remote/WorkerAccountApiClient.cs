using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NineToOne.Accounts.Oidc;
namespace NineToOne.Accounts.Remote;
public enum ApiFailure { None, InvalidInput, Unavailable, InvalidToken, PermissionDenied, Limited, Conflict, InvalidResponse, CompletionUnknown }
public sealed record ApiResult<T>(T? Value,ApiFailure Failure,int? RetryAfterSeconds=null);
public sealed record RemoteCurrent(Guid AccountID,string DisplayName);
public sealed record RemoteProfile(Guid AccountID,string Name,string Username,string? Icon,string? Pronouns,string? Job,long Revision);
public sealed record RemoteSession(Guid SessionID,Guid AccountID,string DeviceName,DateTimeOffset CreatedAt,
 DateTimeOffset ExpiresAt,DateTimeOffset? RevokedAt,string? RegisteredClientID);
public sealed record RemoteMutationAcknowledgement(bool Acknowledged);
public sealed class WorkerAccountApiClient : IDisposable
{
 private readonly HttpClient http;private readonly OidcResourceConsumer consumer;private readonly TokenPolicy policy;
 private readonly TimeProvider clock;private readonly Uri origin;
 public WorkerAccountApiClient(Uri origin,OidcResourceConsumer consumer,TokenPolicy policy,TimeProvider clock)
 :this(origin,consumer,policy,clock,new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){}
 internal WorkerAccountApiClient(Uri origin,OidcResourceConsumer consumer,TokenPolicy policy,TimeProvider clock,HttpMessageHandler handler)
 {if(origin.Scheme!="https"||origin.UserInfo.Length!=0||origin.AbsolutePath!="/"||origin.Query.Length!=0||origin.Fragment.Length!=0)throw new ArgumentException("Exact HTTPS Worker origin required");
  this.origin=origin;this.consumer=consumer;this.policy=policy;this.clock=clock;http=new(handler){Timeout=TimeSpan.FromSeconds(15)};}
 private static bool ValidLabel(string? value,int maxLength) =>
  !string.IsNullOrWhiteSpace(value) && value.Length<=maxLength && !value.Any(char.IsControl);
 private static bool MatchesCurrent(RemoteCurrent value,Guid id) =>
  value.AccountID==id && ValidLabel(value.DisplayName,100);
 // The Worker uses an empty username for a profile that has not chosen one yet.
 private static bool MatchesProfile(RemoteProfile profile,Guid id) =>
  profile.AccountID==id && profile.Revision>0 && ValidLabel(profile.Name,100)
  && (profile.Username=="" || ValidLabel(profile.Username,30));
 private bool MatchesSessions(RemoteSession[] sessions,Guid id)
 {
  var now=clock.GetUtcNow();
  var seen=new HashSet<Guid>();
  return sessions.All(s=>s.AccountID==id && s.SessionID!=Guid.Empty && seen.Add(s.SessionID)
   && ValidLabel(s.DeviceName,120) && s.CreatedAt!=default && s.CreatedAt<=now
   && s.ExpiresAt>now && s.RevokedAt is null);
 }

 public Task<ApiResult<RemoteCurrent>> CurrentAsync(string token,CancellationToken ct)
  =>SendAsync<RemoteCurrent>(HttpMethod.Get,"api/account/current",token,"cake:account:read",null,MatchesCurrent,ct);
 public Task<ApiResult<RemoteProfile>> ProfileAsync(string token,CancellationToken ct)
  =>SendAsync<RemoteProfile>(HttpMethod.Get,"api/account/profile",token,"cake:profile:read",null,MatchesProfile,ct);
 // Denial-only private host read admission. The Worker independently checks all authority.
 public Task<ApiResult<RemoteCurrent>> CurrentForHostAsync(string token,Func<bool> readAdmission,CancellationToken ct)
  =>SendAsync<RemoteCurrent>(HttpMethod.Get,"api/account/current",token,"cake:account:read",null,MatchesCurrent,ct,readAdmission:readAdmission);
 public Task<ApiResult<RemoteProfile>> ProfileForHostAsync(string token,Func<bool> readAdmission,CancellationToken ct)
  =>SendAsync<RemoteProfile>(HttpMethod.Get,"api/account/profile",token,"cake:profile:read",null,MatchesProfile,ct,readAdmission:readAdmission);
 // Match resource-api.ts before sending a mutation. The Worker remains authoritative
 // for registration, reserved names, uniqueness and the revision check.
 private static bool ValidProfileField(JsonProperty field)
 {
  if(field.Value.ValueKind==JsonValueKind.Null) return field.Name is "icon" or "pronouns" or "job";
  if(field.Value.ValueKind!=JsonValueKind.String) return false;
  var value=field.Value.GetString()!.Trim();
  return field.Name switch
  {
   "name" => ValidLabel(value,100),
   "username" => value.Length is >=3 and <=30 && value.All(c=>char.IsAsciiLetterOrDigit(c) || c=='_'),
   "pronouns" => ValidLabel(value,60),
   "job" => ValidLabel(value,1000),
   "icon" => ValidLabel(value,2048) && Uri.TryCreate(value,UriKind.Absolute,out var icon)
    && icon.Scheme==Uri.UriSchemeHttps && icon.UserInfo.Length==0,
   _ => false
  };
 }
 public Task<ApiResult<RemoteProfile>> UpdateProfileAsync(string token,long expectedRevision,JsonElement fields,CancellationToken ct)
 {
  // Both revision numbers must be exactly representable by the JavaScript API.
  static Task<ApiResult<RemoteProfile>> Invalid() => Task.FromResult(new ApiResult<RemoteProfile>(null,ApiFailure.InvalidInput));
  if(expectedRevision is <1 or >=9_007_199_254_740_991L || fields.ValueKind!=JsonValueKind.Object
   || System.Text.Encoding.UTF8.GetByteCount(fields.GetRawText())>65536) return Invalid();
  var seen=new HashSet<string>(StringComparer.Ordinal);
  foreach(var field in fields.EnumerateObject())
   if(!seen.Add(field.Name) || !ValidProfileField(field)) return Invalid();
  if(seen.Count==0) return Invalid();
  return SendAsync<RemoteProfile>(HttpMethod.Patch,"api/account/profile",token,"cake:profile:write",new{expectedRevision,fields=fields.Clone()},(x,id)=>MatchesProfile(x,id)&&x.Revision==expectedRevision+1,ct);
 }
 public Task<ApiResult<RemoteSession[]>> SessionsAsync(string token,CancellationToken ct)
  =>SessionsForHostAsync(token,null,ct);
 internal Task<ApiResult<RemoteSession[]>> SessionsForHostAsync(string token,Func<bool>? readAdmission,CancellationToken ct)
  =>SendAsync<RemoteSession[]>(HttpMethod.Get,"api/account/sessions",token,"cake:sessions:read",null,MatchesSessions,ct,readAdmission:readAdmission);
 public Task<ApiResult<RemoteMutationAcknowledgement>> SignOutAsync(string token,CancellationToken ct)
  =>SendAsync<RemoteMutationAcknowledgement>(HttpMethod.Post,"api/account/signout",token,"cake:sessions:revoke",null,(_,_)=>true,ct,true);
 public Task<ApiResult<RemoteMutationAcknowledgement>> RevokeSessionAsync(string token,Guid originalSelectedSessionId,CancellationToken ct)
  =>originalSelectedSessionId==Guid.Empty?Task.FromResult(new ApiResult<RemoteMutationAcknowledgement>(null,ApiFailure.InvalidInput)):
   SendAsync<RemoteMutationAcknowledgement>(HttpMethod.Delete,"api/account/sessions/"+originalSelectedSessionId.ToString("D"),token,"cake:sessions:revoke",null,(_,_)=>true,ct,true);
 public Task<ApiResult<RemoteMutationAcknowledgement>> RevokeOthersAsync(string token,CancellationToken ct)
  =>SendAsync<RemoteMutationAcknowledgement>(HttpMethod.Post,"api/account/revoke-other-sessions",token,"cake:sessions:revoke",null,(_,_)=>true,ct,true);
 private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method,string route,string token,string scope,object? body,Func<T,Guid,bool> matches,CancellationToken ct,bool expectNoContent=false,Func<bool>? readAdmission=null)
 {
  if(string.IsNullOrWhiteSpace(token)) return new(default,ApiFailure.InvalidToken);
  var mutation=method!=HttpMethod.Get;ObservedApiPrincipal? principal;
  try {principal=await consumer.ObserveAsync(token,policy with {RequiredScopes=new HashSet<string>{scope}},clock.GetUtcNow(),ct);}
  catch(Exception error)when(error is HttpRequestException or IOException or JsonException){return new(default,ApiFailure.Unavailable);}
  if(principal is null)return new(default,ApiFailure.InvalidToken);
  if(ct.IsCancellationRequested)return new(default,ApiFailure.Unavailable);
  if(readAdmission is not null)
  {try{if(!readAdmission())return new(default,ApiFailure.Unavailable);}catch(Exception){return new(default,ApiFailure.Unavailable);}}
  // Observation is not a grant: canonical Worker MUST independently verify token/current session/scopes/CAS.
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(15));
  using var request=new HttpRequestMessage(method,new Uri(origin,route));request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
  if(body is not null)request.Content=JsonContent.Create(body);
  try
  {
   using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
   if(response.StatusCode==HttpStatusCode.BadRequest) return new(default,ApiFailure.InvalidInput);
   if(response.StatusCode==HttpStatusCode.Unauthorized)return new(default,ApiFailure.InvalidToken);
   if(response.StatusCode==HttpStatusCode.Forbidden)return new(default,ApiFailure.PermissionDenied);
   if(response.StatusCode==(HttpStatusCode)429)return new(default,ApiFailure.Limited);
   if(response.StatusCode==HttpStatusCode.Conflict)return new(default,ApiFailure.Conflict);
   if(expectNoContent && response.StatusCode==HttpStatusCode.NoContent)
    return new((T)(object)new RemoteMutationAcknowledgement(true),ApiFailure.None);
   if(response.StatusCode!=HttpStatusCode.OK || expectNoContent)return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.Unavailable);
   if(response.Content.Headers.ContentLength>65536)return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);
   await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);using var bytes=new MemoryStream();var buffer=new byte[4096];int read;
   while((read=await stream.ReadAsync(buffer,deadline.Token))>0){if(bytes.Length+read>65536)return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);bytes.Write(buffer,0,read);}
   using var document=JsonDocument.Parse(bytes.ToArray(),new JsonDocumentOptions{MaxDepth=12});
   var payload=document.RootElement;
   static bool Unique(JsonElement e){if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var item in e.EnumerateObject())if(!names.Add(item.Name)||!Unique(item.Value))return false;}else if(e.ValueKind==JsonValueKind.Array){foreach(var item in e.EnumerateArray())if(!Unique(item))return false;}return true;}
   if(payload.ValueKind!=JsonValueKind.Object || !Unique(payload))return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);
   if(typeof(T)==typeof(RemoteProfile))
   {if(!payload.TryGetProperty("profile",out var profile)||profile.ValueKind!=JsonValueKind.Object)return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);payload=profile;}
   else if(typeof(T)==typeof(RemoteSession[]))
   {if(!payload.TryGetProperty("sessions",out var sessions)||sessions.ValueKind!=JsonValueKind.Array||sessions.GetArrayLength()>4096)return new(default,ApiFailure.InvalidResponse);payload=sessions;}
   static bool CanonicalAccount(JsonElement row)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty("accountId",out var a)&&a.ValueKind==JsonValueKind.String&&Guid.TryParseExact(a.GetString(),"D",out var id)&&id!=Guid.Empty&&id.ToString("D")==a.GetString();
   if(typeof(T)==typeof(RemoteSession[]))
   {foreach(var row in payload.EnumerateArray())if(!CanonicalAccount(row)||!row.TryGetProperty("sessionId",out var s)||s.ValueKind!=JsonValueKind.String||!Guid.TryParseExact(s.GetString(),"D",out var sid)||sid==Guid.Empty||sid.ToString("D")!=s.GetString())return new(default,ApiFailure.InvalidResponse);}
   else if(!CanonicalAccount(payload))return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);
   var value=JsonSerializer.Deserialize<T>(payload.GetRawText(),new JsonSerializerOptions { PropertyNameCaseInsensitive=true });
   return value is not null&&matches(value,principal.AccountId)?new(value,ApiFailure.None):new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);
  }
  catch(JsonException)
  {return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.InvalidResponse);}
  catch(Exception error)when(error is HttpRequestException or IOException or OperationCanceledException)
  {return new(default,mutation?ApiFailure.CompletionUnknown:ApiFailure.Unavailable);}
 }
 public void Dispose()=>http.Dispose();
}
