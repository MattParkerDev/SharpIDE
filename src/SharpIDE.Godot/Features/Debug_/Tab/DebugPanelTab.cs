using Ardalis.GuardClauses;
using Godot;
using SharpIDE.Application.Features.Debugging;
using SharpIDE.Application.Features.Events;
using SharpIDE.Application.Features.Run;
using SharpIDE.Application.Features.SolutionDiscovery;
using SharpIDE.Godot.Features.Debug_.Tab.SubTabs;
using SharpIDE.Godot.Features.TerminalBase;

namespace SharpIDE.Godot.Features.Debug_.Tab;

public partial class DebugPanelTab : Control
{
	private SharpIdeTerminal _terminal = null!;
	private ThreadsVariablesSubTab _threadsVariablesSubTab = null!;
	private Task _writeTask = Task.CompletedTask;
	private TabContainer _tabContainer = null!;
	private TabBar _subTabBar = null!;
	private Button _continueButton = null!;
	private Button _stepOverButton = null!;
	private Button _stepIntoButton = null!;
	private Button _stepOutButton = null!;
	private Button _stopButton = null!;
	private int? _stoppedThreadId; // null when not at a stop point

	[Inject] private readonly RunService _runService = null!;

	public SharpIdeProjectModel Project { get; set; } = null!;
	public int TabBarTab { get; set; }
	/// <summary>Whether this tab's run/debug session is live. A project can be debugging while its run tab is from a previous, finished run</summary>
	public bool IsRunning { get; private set; }
	public bool CloseWhenStopped { get; set; }

	public override void _EnterTree()
	{
		_threadsVariablesSubTab = GetNode<ThreadsVariablesSubTab>("%ThreadsVariablesSubTab");
		_threadsVariablesSubTab.Project = Project;
	}

	public override void _Ready()
	{
		_terminal = GetNode<SharpIdeTerminal>("%SharpIdeTerminal");
		_tabContainer = GetNode<TabContainer>("%TabContainer");
		_subTabBar = GetNode<TabBar>("%SubTabBar");
		_continueButton = GetNode<Button>("%ContinueButton");
		_stepOverButton = GetNode<Button>("%StepOverButton");
		_stepIntoButton = GetNode<Button>("%StepIntoButton");
		_stepOutButton = GetNode<Button>("%StepOutButton");
		_stopButton = GetNode<Button>("%StopButton");
		_stopButton.Pressed += OnStopButtonPressed;
		_continueButton.Pressed += () => SendDebuggerStep(_runService.SendDebuggerContinue);
		_stepOverButton.Pressed += () => SendDebuggerStep(_runService.SendDebuggerStepOver);
		_stepIntoButton.Pressed += () => SendDebuggerStep(_runService.SendDebuggerStepInto);
		_stepOutButton.Pressed += () => SendDebuggerStep(_runService.SendDebuggerStepOut);
		// The TabContainer's own tabs are hidden so the debugger buttons can sit beside the sub-tabs; this TabBar drives it instead
		_subTabBar.ClearTabs();
		for (var i = 0; i < _tabContainer.GetTabCount(); i++) _subTabBar.AddTab(_tabContainer.GetTabTitle(i));
		_subTabBar.CurrentTab = _tabContainer.CurrentTab;
		_subTabBar.TabChanged += tab => _tabContainer.CurrentTab = (int)tab;
		GlobalEvents.Instance.DebuggerExecutionStopped.Subscribe(OnDebuggerExecutionStopped);
		GlobalEvents.Instance.DebuggerExecutionContinued.Subscribe(OnDebuggerExecutionContinued);
		Project.ProjectStoppedRunning.Subscribe(OnProjectStoppedRunning);
	}

	public override void _ExitTree()
	{
		GlobalEvents.Instance.DebuggerExecutionStopped.Unsubscribe(OnDebuggerExecutionStopped);
		GlobalEvents.Instance.DebuggerExecutionContinued.Unsubscribe(OnDebuggerExecutionContinued);
		Project.ProjectStoppedRunning.Unsubscribe(OnProjectStoppedRunning);
	}

	private async Task OnDebuggerExecutionStopped(ExecutionStopInfo executionStopInfo)
	{
		if (executionStopInfo.Project != Project) return;
		await this.InvokeAsync(() => SetStoppedThread(executionStopInfo.ThreadId));
	}

	private async Task OnDebuggerExecutionContinued(SharpIdeProjectModel project)
	{
		if (project != Project) return;
		await this.InvokeAsync(() => SetStoppedThread(null));
	}

	private async Task OnProjectStoppedRunning()
	{
		await this.InvokeAsync(() => SetStoppedThread(null));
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

	private void SendDebuggerStep(Func<SharpIdeProjectModel, int, CancellationToken, Task> sendStep)
	{
		if (_stoppedThreadId is not { } threadId) return;
		// Disable straight away, so repeated clicks don't queue up steps before the continued event arrives
		SetStoppedThread(null);
		_ = Task.GodotRun(() => sendStep(Project, threadId, CancellationToken.None));
	}

	private void SetStoppedThread(int? threadId)
	{
		_stoppedThreadId = threadId;
		var disabled = threadId is null;
		_continueButton.Disabled = disabled;
		_stepOverButton.Disabled = disabled;
		_stepIntoButton.Disabled = disabled;
		_stepOutButton.Disabled = disabled;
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

	public void ShowSelectedStackFrame()
	{
		_threadsVariablesSubTab.ShowSelectedStackFrame();
	}
}
