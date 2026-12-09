using System.Runtime.CompilerServices;

// The CUI domain fixture owns the real store but supplies a synthetic final
// predicate. The private NativeHost effect owner separately validates a sealed Home bind entry.
[assembly: InternalsVisibleTo("HavenOS.Files.CUI.Tests")]
[assembly: InternalsVisibleTo("HavenOS.Files.NativeHost")]
