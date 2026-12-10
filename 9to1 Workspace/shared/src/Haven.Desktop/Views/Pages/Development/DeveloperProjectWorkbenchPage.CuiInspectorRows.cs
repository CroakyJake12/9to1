using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

// ICuiRepeatItemBindingContext is implemented once for the whole partial
// class in DeveloperProjectWorkbenchPage.RepeatItems.cs (the superset
// switch: binding-context passthrough plus every plain-record row type).
// This file previously carried a subset duplicate from the f9a line; the
// V8 consolidation merge removed it (duplicate explicit implementation
// CS8646) in favour of the RepeatItems implementation.
public sealed partial class DeveloperProjectWorkbenchPage : ICuiRepeatItemBindingContext
{
}
