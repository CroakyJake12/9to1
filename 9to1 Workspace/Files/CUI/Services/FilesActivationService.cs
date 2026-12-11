using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace HavenOS.Files.CUI
{
    public enum ActivationUnavailableReason
    {
        None = 0,
        NoRegisteredHandler = 1,
        FileNotFound = 2,
        WorkspaceUnavailable = 3
    }

    public class ActivationResult
    {
        public bool IsResolved { get; init; }
        public string? OwnerId { get; init; }
        public string? WorkspaceId { get; init; }
        public ActivationUnavailableReason UnavailableReason { get; init; }
        public string Message { get; init; } = string.Empty;
    }

    public class FilesActivationService
    {
        // Read-only association map consumed from Haven.Desktop registration
        private static readonly Dictionary<string, (string Owner, string Workspace)> KnownAssociations = new(StringComparer.OrdinalIgnoreCase)
        {
            [".txt"]    = ("native-ember8-files6", "files6-workspace"),
            [".canvas"] = ("canvas-owner", "canvas-workspace"),
            [".present"]= ("present-owner", "present-workspace"),
            [".write"]  = ("write-owner", "write-workspace"),
        };

        public Task<ActivationResult> ActivateAsync(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return Task.FromResult(new ActivationResult
                {
                    IsResolved = false,
                    UnavailableReason = ActivationUnavailableReason.FileNotFound,
                    Message = $"File not found: {filePath}"
                });
            }

            var ext = Path.GetExtension(filePath);

            if (KnownAssociations.TryGetValue(ext, out var association))
            {
                return Task.FromResult(new ActivationResult
                {
                    IsResolved = true,
                    OwnerId = association.Owner,
                    WorkspaceId = association.Workspace,
                    UnavailableReason = ActivationUnavailableReason.None,
                    Message = $"Resolved to {association.Owner}"
                });
            }

            return Task.FromResult(new ActivationResult
            {
                IsResolved = false,
                UnavailableReason = ActivationUnavailableReason.NoRegisteredHandler,
                Message = $"No registered handler for extension '{ext}'"
            });
        }
    }
}