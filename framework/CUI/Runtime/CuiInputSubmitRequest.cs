using Avalonia.Controls;
using Avalonia.Input;

namespace CakeOS.Cui.Runtime;

[Flags]
public enum CuiInputSubmitModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Meta = 8
}

/// <summary>The exact text input and accepted Enter key gesture that initiated a CUI submit
/// action. This object is supplied as the action's <c>{Binding Event}</c> parameter.</summary>
public sealed record CuiInputSubmitRequest(TextBox Sender, Key Key, CuiInputSubmitModifiers Modifiers)
{
    // Only the owner of this exact gesture may report a preflight refusal.
    // The loader consumes the key and can admit a later, separate gesture.
    internal bool DeclinedBeforeDispatch { get; private set; }

    /// <summary>Call only when validation refused this input before starting a send,
    /// queue or other operation. This does not execute, replay or approve any action.</summary>
    public void DeclineBeforeDispatch() => DeclinedBeforeDispatch = true;

    public bool Shift => Modifiers.HasFlag(CuiInputSubmitModifiers.Shift);
    public bool Control => Modifiers.HasFlag(CuiInputSubmitModifiers.Control);
    public bool Alt => Modifiers.HasFlag(CuiInputSubmitModifiers.Alt);
    public bool Meta => Modifiers.HasFlag(CuiInputSubmitModifiers.Meta);
}
