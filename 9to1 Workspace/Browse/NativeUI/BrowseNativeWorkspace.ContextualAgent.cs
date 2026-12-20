using CakeOS.Cui;
using CakeOS.Cui.Language;

namespace HavenOS.Apps.Browse;

/// <summary>
/// Browse-side host partition for the Haven contextual-agent entry. Context
/// identity, targets, captured source/scope and access are owned by the
/// canonical service behind the injected host; Browse owns only this command
/// admission and panel publication.</summary>
public sealed partial class BrowseNativeWorkspace
{
    private async Task RunContextualAgentCommandAsync(Task start, string command, CancellationToken token,
        CommandInvocation invocation)
    {
        var prior = LogicalDriver.Value; LogicalDriver.Value = invocation;
        try
        {
            await start;
            token.ThrowIfCancellationRequested();
            if (_contextualAgent is null) return;
            try
            {
                if (command == "9to1.Browse.ToggleContextAgent")
                    await _contextualAgent.ToggleAsync(token);
                else
                    await _contextualAgent.CloseAsync(token);
                _status = _contextualAgent.Status;
            }
            catch (OperationCanceledException)
            {
                _status = "Cancelled: the contextual agent request was cancelled.";
            }
            catch (Exception failure)
            {
                _status = "Context agent failed: " + failure.Message;
                throw;
            }
            if (IsOriginalPublicationCurrent) { ApplySnapshot(_chrome.State); Changed(); }
        }
        finally
        {
            invocation.Active = false;
            LogicalDriver.Value = prior;
        }
    }
}
