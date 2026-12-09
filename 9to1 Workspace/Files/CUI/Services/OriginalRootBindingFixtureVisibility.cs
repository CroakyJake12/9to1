using System.Runtime.CompilerServices;

// The CUI domain fixture owns the real store but supplies a synthetic final
// predicate. NativeHost and production routing have no access to the staging CAS.
[assembly: InternalsVisibleTo("HavenOS.Files.CUI.Tests")]
