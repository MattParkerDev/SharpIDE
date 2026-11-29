using Ardalis.GuardClauses;
using Godot;
using SharpIDE.Application.Features.Run;
using SharpIDE.Application.Features.SolutionDiscovery;
using SharpIDE.Godot.Features.TerminalBase;

namespace SharpIDE.Godot.Features.Run;

public partial class RunPanelTab : Control
{
	private SharpIdeTerminal _terminal = null!;
	private Task _writeTask = Task.CompletedTask;
	private Button _stopButton = null!;

	[Inject] private readonly RunService _runService = null!;

	public SharpIdeProjectModel Project { get; set; } = null!;
	public int TabBarTab { get; set; }
	/// <summary>Whether this tab's run/debug session is live. A project can be debugging while its run tab is from a previous, finished run</summary>
	public bool IsRunning { get; private set; }
	public bool CloseWhenStopped { get; set; }

	public override void _Ready()
	{
		_terminal = GetNode<SharpIdeTerminal>("%SharpIdeTerminal");
		_stopButton = GetNode<Button>("%StopButton");
		_stopButton.Pressed += OnStopButtonPressed;
	}

	[RequiresGodotUiThread]
	public void SetRunning(bool isRunning)
	{
		IsRunning = isRunning;
		_stopButton.Disabled = isRunning is false;
	}

	private void OnStopButtonPressed()
	{
		if (IsRunning is false) return;
		_stopButton.Disabled = true; // Re-enabled if the project is started again
		_ = Task.GodotRun(() => _runService.CancelRunningProject(Project));
	}

	public void StartProjectProcessIo()
	{
		if (_writeTask.IsCompleted is not true)
		{
			GD.PrintErr("Attempted to start writing from project output, but a write task is already running.");
			return;
		}
		Guard.Against.Null(Project.ProcessStandardIo);
		Guard.Against.Null(Project.ProcessStandardIo.OutputReader);
		Guard.Against.Null(Project.ProcessStandardIo.StdinWriter);
		_terminal.AttachProcessIo(Project.ProcessStandardIo);
		_writeTask = Task.GodotRun(async () =>
		{
			var reader = Project.ProcessStandardIo.OutputReader;
			Guard.Against.Null(reader);
			while (true)
			{
				var result = await reader.ReadAsync();
				var buffer = result.Buffer;
				foreach (var segment in buffer)
				{
					_terminal.Write(segment.Span, translateLineEndings: !Project.ProcessStandardIo.IsPty);
				}
				reader.AdvanceTo(buffer.End);
				if (result.IsCompleted) break;
			}
			await reader.CompleteAsync();
			Project.ProcessStandardIo.OutputReadComplete.SetResult();
			_terminal.DetachProcessIo(Project.ProcessStandardIo);
			await Project.ProcessStandardIo.StdinWriter.CompleteAsync();
			Project.ProcessStandardIo.StdinWriteComplete.SetResult();
		});
	}

	public void ClearTerminal()
	{
		_terminal.ClearTerminal();
	}
}
