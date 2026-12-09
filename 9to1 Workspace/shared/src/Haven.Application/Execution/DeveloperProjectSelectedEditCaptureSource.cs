namespace Haven.Application;

/// <summary>One selected existing file for a bounded native manual save. The result cannot be
/// used as a project manifest, a setup effect, a CREATE permit or a process-wide source capture.</summary>
public interface IDeveloperProjectSelectedEditCaptureSource
{
    Task<IDeveloperProjectOriginalExistingSourceCapture> CaptureOriginalSelectedEditFileAsync(
        IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection selection,
        IDeveloperProjectOriginalReadAdmission read, string relativePath, CancellationToken token);

    bool IsIssuedOriginalSelectedEditFile(IDeveloperProjectOriginalExistingSourceCapture capture,
        IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection selection);
}
