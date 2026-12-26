using Haven.Core;

namespace Haven.Application;

public sealed partial class ChatSessionService
{
    // Only an answer is published. The extra turns have no tools, retain the
    // same model and permissions, and cannot add a message or mutate a project.
    private static string ReviewInstruction(int remaining) => remaining > 1
        ? "Check the draft against every requirement in the original request. Inspect assumptions, omissions and factual mistakes. Return only an improved answer. Do not invent actions, grant permissions or include private reasoning."
        : "Check the original question, draft and recorded results. Return only the final answer in the requested format. Preserve correct details, correct errors and never claim unsupported actions. Do not include critique or private reasoning.";

    private static string OutcomeInstruction(ModelOutcome outcome, bool task) => (outcome, task) switch
    {
        (ModelOutcome.QuickResponse, _) => "Give a concise, direct answer.",
        (ModelOutcome.CarefulResponse, _) => "Check the relevant details and give a clear answer.",
        (ModelOutcome.ThoroughResponse, _) => "Examine the important assumptions and give a thorough, well-supported answer.",
        (ModelOutcome.QuickTask, true) => "Complete the requested task directly and check the result.",
        (ModelOutcome.ComplexTask, true) => "Break down the task, resolve dependencies and verify the result.",
        (ModelOutcome.DifficultTask, true) => "Investigate alternatives, carry out the task and independently check the result and remaining risks.",
        (ModelOutcome.AutonomousWork, true) => "Work towards the requested objective through successive steps. Use the available tools while progress is possible. Verify the result. Stop only when complete, stopped by the user or blocked by a concrete constraint. State the result and evidence, or explain the blocker. Respect all limits and approvals.",
        _ => "Respond to the current discussion without starting another task."
    };
}
