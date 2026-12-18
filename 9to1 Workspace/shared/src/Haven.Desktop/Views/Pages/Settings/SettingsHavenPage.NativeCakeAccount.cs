#if !ANDROID
using Avalonia.Controls;
using Haven.Desktop.Accounts;
using Haven.UI;
using Haven.UI.Components;
using Microsoft.Extensions.DependencyInjection;
namespace Haven.Desktop.Views.Pages.Settings;
public sealed partial class SettingsHavenPage
{
 private Haven.UI.Components.Button? _nativeCakeAccountButton;
 private void InitializeNativeCakeAccount()
 {
  _nativeCakeAccountButton=new(){Name="Settings.CakeAccount",Content="CAKE ID account",Variant=ButtonVariant.Secondary};
  _nativeCakeAccountButton.Accessibility.AccessibleName="Open CAKE ID account sign-in, profile and sessions";
  _nativeCakeAccountButton.SetValue(HavenProperties.MinHeight,HavenLength.Px(40));
  _nativeCakeAccountButton.SetValue(HavenProperties.Padding,HavenThickness.Parse("0px 18px"));
  _nativeCakeAccountButton.SetValue(HavenProperties.Radius,HavenCornerRadius.Uniform(HavenLength.Px(12)));
  _nativeCakeAccountButton.Invoked+=OnNativeCakeAccountInvoked;
  var accountRow=new Container{Name="Settings.CakeAccount.Row",Layout=HavenLayout.Horizontal};
  accountRow.SetValue(HavenProperties.Width,HavenLength.Percent(100));
  accountRow.SetValue(HavenProperties.MaxWidth,HavenLength.Px(860));
  accountRow.Add(_nativeCakeAccountButton);
  _route.Content.Add(accountRow);
 }
 private void OnNativeCakeAccountInvoked(object? sender,EventArgs e)
 {
  if(_disposed||App.IsOriginalDesktopRetiring)return;
  var owner=App.Services?.GetService<NativeCakeAccountUiOwner>()??throw new InvalidOperationException("Native account owner is unavailable");
  // Request-only callback. SAME Open task is published/retained by the app owner before native callbacks.
  _ = owner.OpenAsync(TopLevel.GetTopLevel(this) as Window);
 }
 private void DetachNativeCakeAccount()
 {if(_nativeCakeAccountButton is {} button)button.Invoked-=OnNativeCakeAccountInvoked;_nativeCakeAccountButton=null;}
}

#endif
