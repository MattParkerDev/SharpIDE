using Godot;

namespace SharpIDE.Godot.Features.Run;

public static class TerminateProcessConfirmation
{
	/// <returns>True if the user chose to terminate the process</returns>
	public static Task<bool> Show(Node parent, string processName)
	{
		var confirmedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		var confirmationDialog = new ConfirmationDialog
		{
			Title = $"Process '{processName}' Is Running",
			DialogText = $"Do you want to terminate the process '{processName}'?",
			OkButtonText = "Terminate",
			CancelButtonText = "Cancel"
		};
		confirmationDialog.Confirmed += () =>
		{
			confirmedTcs.TrySetResult(true);
			confirmationDialog.QueueFree();
		};
		confirmationDialog.Canceled += () =>
		{
			confirmedTcs.TrySetResult(false);
			confirmationDialog.QueueFree();
		};
		parent.AddChild(confirmationDialog);
		confirmationDialog.PopupCentered();
		return confirmedTcs.Task;
	}
}
