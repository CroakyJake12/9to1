# Spaces, conversations and task context

Spaces belongs to Coordinate. The registry owns each Space’s durable identity. Choosing a Space, Assistant or Specialist can provide context for Chat. Starting a task and granting an action are separate decisions.

The task workspace uses the existing conversation and coordinator services. A development project reference records the originating workspace, project, root and repository binding. Recheck permissions and the current revision before acting on that reference.

## Blitz in Chat

Blitz is off by default. Enable it in Settings under AI & Inference. View Only permits observation of the selected in-app surface. On also permits interaction subject to the chat’s tools, approval mode and model permissions. Temporary annotations have their own Ask, Allow or Block choice. Virtual keyboard input can fill an empty, unfocused Chat draft for manual review.

To work with a document, use a saved, single-model Chat with a local tool-capable model and the full tool set. Attach Blitz and the open Work tab. Keep the document visible beside Chat. If Ask opens Chat over the chosen tab, place the two tabs in split view and send the retained draft. A cloud document review stays limited to the reviewed question and recipient.

The current turn can point out a step or show a practice question with a hint and a separately revealable answer. In Canvas, pan, zoom and reset affect the view. Drawing a line or stroke requests review through Home. Check the actual save result in Canvas. A request is not proof of a saved stroke.

Use the Blitz panel to pause between actions, clear an annotation, resume or take over. Taking over prevents the same turn from reacquiring the surface. Switching a target requires a fresh observation. A previously sent attachment chip does not grant access.

## Story Sequences

Open Story Sequences in the Spaces catalogue. Choose **Stories and reader** in its sidebar. Create a story, save the first step and add more steps. Information and Checkpoint steps have one continuation. Choices require at least two answers, including one that is always available. Outcomes end the path.

Select a step in the outline to edit it. Connect a labelled route to another step. Choose a route to revise its target, move it or require a visit to a specific step. The route map uses the same graph renderer as conversation actions. Reordering the outline leaves route destinations intact.

Validate before publication. Preview uses disposable progress. Publishing to this profile preserves an existing reader’s attempt at its original revision. **Start over** requires confirmation before replacing that progress. This local editor does not publish to other users or submit linked activities.

## Verification scope

Use the normal application entry point and disposable data. Exercise the shared composer, profile switch, declined permissions, cancellation, interruption and restore. Review a requested Canvas change in Home and check it after re-opening the drawing. For a story, verify both paths of a choice, an impossible condition, independent preview progress, publication and resume across restart. Verify that a concurrent edit is refused without overwriting the other window.

[Shared Chat](UI/Chat/ChatSpace.cui) · [Chat controller](Source/Chat/ChatSpaceController.cs) · [Story editor](UI/Home/SpacesHome.cui) · [Task workspace](Source/Tasks) · [Blitz source and provenance](../shared/src/Haven.Desktop/Views/Pages/Blitz/Freefall/README.md)
