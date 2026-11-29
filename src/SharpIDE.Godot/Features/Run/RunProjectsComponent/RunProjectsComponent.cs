using System.Collections.Specialized;
using Godot;
using ObservableCollections;
using R3;
using SharpIDE.Application.Features.SolutionDiscovery;

namespace SharpIDE.Godot.Features.Run.RunProjectsComponent;

public partial class RunProjectsComponent : MarginContainer
{
	private Button _projectListMenuButton = null!;
	private Button _runButton = null!;
	private Button _debugButton = null!;
	private Button _stopButton = null!;
	private Control _animatedTextureParentControl = null!;
	private AnimationPlayer _buildAnimationPlayer = null!;
	private Popup _runMenuPopup = null!;
	private VBoxContainer _runMenuPopupVbox = null!;
	private readonly List<RunMenuItemContainer> _runMenuItemContainers = [];
	private RunMenuItemContainer? _activeRunMenuItemContainer;
	private IDisposable? _activeProjectNameSubscription;
	private string _loadingText = null!;

	private readonly PackedScene _runMenuItemScene = ResourceLoader.Load<PackedScene>("res://Features/Run/RunMenuItem.tscn");
	private readonly StringName _buildAnimationName = "BuildingAnimation";

	[Inject] private readonly SharpIdeSolutionAccessor _sharpIdeSolutionAccessor = null!;
	public override void _Ready()
	{
		_runMenuPopup = GetNode<Popup>("%RunMenuPopup");
		_projectListMenuButton = GetNode<Button>("%ProjectListMenuButton");
		_runButton = GetNode<Button>("%RunButton");
		_debugButton = GetNode<Button>("%DebugButton");
		_stopButton = GetNode<Button>("%StopButton");
		_animatedTextureParentControl = GetNode<Control>("%AnimatedTextureParentControl");
		_buildAnimationPlayer = GetNode<AnimationPlayer>("AnimationPlayer");
		_runMenuPopupVbox = _runMenuPopup.GetNode<VBoxContainer>("MarginContainer/VBoxContainer");
		_loadingText = _projectListMenuButton.Text;
		_runMenuPopupVbox.MinimumSizeChanged += OnRunMenuMinimumSizeChanged;
		_runMenuPopup.PopupHide += OnRunMenuPopupHidden;
		_projectListMenuButton.Pressed += OnProjectListMenuButtonPressed;
		_runButton.Pressed += OnRunButtonPressed;
		_debugButton.Pressed += OnDebugButtonPressed;
		_stopButton.Pressed += OnStopButtonPressed;
		_ = Task.GodotRun(AsyncReady);
	}

	public override void _ExitTree()
	{
		UnsubscribeFromActiveProjectRunState();
		_activeProjectNameSubscription?.Dispose();
		foreach (var container in _runMenuItemContainers)
		{
			container.ProjectSubscription?.Dispose();
			if (container.MenuItem is { } menuItem) menuItem.BuildingStateChanged -= OnRunMenuItemBuildingStateChanged;
		}
		_runMenuItemContainers.Clear();
	}

	public async Task AsyncReady()
	{
		await _sharpIdeSolutionAccessor.SolutionReadyTcs.Task;
		var solutionModel = _sharpIdeSolutionAccessor.SolutionModel;
		await this.InvokeAsync(() => BindToProjects(solutionModel.AllProjects));
	}

	[RequiresGodotUiThread]
	private void BindToProjects(ObservableHashSet<SharpIdeProjectModel> projects)
	{
		var projectsView = projects.CreateView(_ => new RunMenuItemContainer());
		foreach (var project in projectsView.Unfiltered.ToList())
			BindProject(project.Value, project.View);

		projectsView.ObserveChanged().SubscribeOnThreadPool().ObserveOnThreadPool()
			.SubscribeAwait(async (e, ct) => await this.InvokeAsync(() =>
			{
				switch (e.Action)
				{
					case NotifyCollectionChangedAction.Add:
						BindProject(e.NewItem.Value, e.NewItem.View);
						break;
					case NotifyCollectionChangedAction.Remove:
						UnbindProject(e.OldItem.View);
						break;
				}
			}), configureAwait: false).AddTo(this);
		UpdateRunMenuButton(); // handles solutions with no projects at all
	}

	[RequiresGodotUiThread]
	private void BindProject(SharpIdeProjectModel project, RunMenuItemContainer runMenuItemContainer)
	{
		runMenuItemContainer.Project = project;
		_runMenuItemContainers.Add(runMenuItemContainer);
		runMenuItemContainer.ProjectSubscription = project.ActiveMsBuildProjectLoadResult.SubscribeOnThreadPool().ObserveOnThreadPool()
			.SubscribeAwait(async (_, ct) => await this.InvokeAsync(() => UpdateProjectDisplay(project, runMenuItemContainer)), configureAwait: false);
	}

	[RequiresGodotUiThread]
	private void UpdateProjectDisplay(SharpIdeProjectModel project, RunMenuItemContainer runMenuItemContainer)
	{
		if (!_runMenuItemContainers.Contains(runMenuItemContainer)) return;

		if (project.IsLoaded && project.IsRunnable)
		{
			if (runMenuItemContainer.MenuItem is null)
			{
				var runMenuItem = _runMenuItemScene.Instantiate<RunMenuItem>();
				runMenuItem.Project = project;
				runMenuItem.Selected += OnRunMenuItemSelected;
				runMenuItem.BuildingStateChanged += OnRunMenuItemBuildingStateChanged;
				_runMenuPopupVbox.AddChild(runMenuItem);
				runMenuItemContainer.MenuItem = runMenuItem;
				if (_activeRunMenuItemContainer is null) SetActiveRunMenuItem(runMenuItemContainer);
			}
		}
		else if (runMenuItemContainer.MenuItem is not null)
		{
			// Set active to a different project since this one is no longer runnable
			if (_activeRunMenuItemContainer == runMenuItemContainer)
			{
				SetActiveRunMenuItem(GetFirstAvailableRunMenuItem(runMenuItemContainer));
			}
			runMenuItemContainer.MenuItem.BuildingStateChanged -= OnRunMenuItemBuildingStateChanged;
			runMenuItemContainer.MenuItem.QueueFree();
			runMenuItemContainer.MenuItem = null;
		}

		UpdateRunMenuButton();
	}

	[RequiresGodotUiThread]
	private void UnbindProject(RunMenuItemContainer runMenuItemContainer)
	{
		runMenuItemContainer.ProjectSubscription?.Dispose();
		if (_activeRunMenuItemContainer == runMenuItemContainer)
			SetActiveRunMenuItem(GetFirstAvailableRunMenuItem(runMenuItemContainer));
		if (runMenuItemContainer.MenuItem is { } menuItem)
		{
			menuItem.BuildingStateChanged -= OnRunMenuItemBuildingStateChanged;
			menuItem.QueueFree();
		}
		_runMenuItemContainers.Remove(runMenuItemContainer);
		UpdateRunMenuButton();
	}

	[RequiresGodotUiThread]
	private RunMenuItemContainer? GetFirstAvailableRunMenuItem(RunMenuItemContainer? excluded = null)
	{
		return _runMenuItemContainers.FirstOrDefault(container => container != excluded && container.MenuItem is not null);
	}

	[RequiresGodotUiThread]
	private void OnRunMenuItemSelected(RunMenuItem runMenuItem)
	{
		var container = _runMenuItemContainers.Single(container => container.MenuItem == runMenuItem);
		SetActiveRunMenuItem(container);
		_runMenuPopup.Hide();
	}

	[RequiresGodotUiThread]
	private void SetActiveRunMenuItem(RunMenuItemContainer? container)
	{
		UnsubscribeFromActiveProjectRunState();
		_activeProjectNameSubscription?.Dispose();
		_activeProjectNameSubscription = null;
		_activeRunMenuItemContainer = container;

		if (container?.MenuItem is not { } menuItem)
		{
			UpdateRunMenuButton();
			return;
		}

		SubscribeToActiveProjectRunState();
		_projectListMenuButton.Text = menuItem.Project.Name.Value;
		_activeProjectNameSubscription = menuItem.Project.Name.Skip(1).SubscribeOnThreadPool().ObserveOnThreadPool()
			.SubscribeAwait(async (name, ct) => await this.InvokeAsync(() =>
			{
				if (_activeRunMenuItemContainer == container)
					_projectListMenuButton.Text = name;
			}), configureAwait: false);
		UpdateRunMenuButton();
	}

	private void SubscribeToActiveProjectRunState()
	{
		if (_activeRunMenuItemContainer?.MenuItem?.Project is not { } project) return;
		project.ProjectStartedRunning.Subscribe(OnActiveProjectRunStateChanged);
		project.ProjectStoppedRunning.Subscribe(OnActiveProjectRunStateChanged);
		project.ProjectRunFailed.Subscribe(OnActiveProjectRunStateChanged);
	}

	private void UnsubscribeFromActiveProjectRunState()
	{
		if (_activeRunMenuItemContainer?.MenuItem?.Project is not { } project) return;
		project.ProjectStartedRunning.Unsubscribe(OnActiveProjectRunStateChanged);
		project.ProjectStoppedRunning.Unsubscribe(OnActiveProjectRunStateChanged);
		project.ProjectRunFailed.Unsubscribe(OnActiveProjectRunStateChanged);
	}

	private async Task OnActiveProjectRunStateChanged()
	{
		await this.InvokeAsync(UpdateRunMenuButton);
	}

	[RequiresGodotUiThread]
	private void OnRunMenuItemBuildingStateChanged(RunMenuItem runMenuItem)
	{
		if (_activeRunMenuItemContainer?.MenuItem == runMenuItem)
			UpdateRunMenuButton();
	}

	[RequiresGodotUiThread]
	private void UpdateRunMenuButton()
	{
		_projectListMenuButton.Disabled = _runMenuItemContainers.All(s => s.MenuItem is null);
		var activeProject = _activeRunMenuItemContainer?.MenuItem?.Project;
		var hasActiveProject = activeProject is not null;
		if (!hasActiveProject)
		{
			var anyProjectLoading = _runMenuItemContainers.Any(s => s.Project?.IsLoading is true);
			_projectListMenuButton.Text = anyProjectLoading ? _loadingText : "No runnable projects";
		}
		var isRunning = activeProject?.Running is true;
		var isBuilding = _activeRunMenuItemContainer?.MenuItem?.IsBuilding is true;
		_runButton.Visible = !isRunning && !isBuilding;
		_debugButton.Visible = !isRunning && !isBuilding;
		_stopButton.Visible = isRunning;
		_animatedTextureParentControl.Visible = isBuilding;
		if (isBuilding)
			_buildAnimationPlayer.Play(_buildAnimationName);
		else
			_buildAnimationPlayer.Stop();
		_runButton.Disabled = !hasActiveProject;
		_debugButton.Disabled = !hasActiveProject;
		_stopButton.Disabled = !isRunning;
		if (_projectListMenuButton.Disabled)
			_runMenuPopup.Hide();
	}

	private void OnProjectListMenuButtonPressed()
	{
		if (_projectListMenuButton.ButtonPressed is false)
		{
			_runMenuPopup.Hide();
			return;
		}

		var buttonPosition = GlobalPosition;
		var buttonSize = Size;
		var popupSize = _runMenuPopup.GetContentsMinimumSize();
		const int buttonHeight = 37;

		_runMenuPopup.Position = new Vector2I(
			(int)(buttonPosition.X + buttonSize.X - popupSize.X + 4),
			(int)buttonPosition.Y + buttonHeight
		);
		_runMenuPopup.Popup();
	}

	private void OnRunMenuPopupHidden()
	{
		// A click on the toggle will turn it off on mouse-up. Other dismissals need to update the toggle state
		if (!_projectListMenuButton.GetGlobalRect().HasPoint(GetGlobalMousePosition()))
			_projectListMenuButton.ButtonPressed = false;
	}

	private void OnRunMenuMinimumSizeChanged()
	{
		Callable.From(_runMenuPopup.ResetSize).CallDeferred();
	}

	private void OnRunButtonPressed()
	{
		if (_activeRunMenuItemContainer?.MenuItem is { } menuItem)
			menuItem.RunProject();
	}

	private void OnDebugButtonPressed()
	{
		if (_activeRunMenuItemContainer?.MenuItem is { } menuItem)
			menuItem.DebugProject();
	}

	private async void OnStopButtonPressed()
	{
		if (_activeRunMenuItemContainer?.MenuItem is { } menuItem)
			await menuItem.StopProject().ConfigureAwait(false);
	}

	private sealed class RunMenuItemContainer
	{
		public SharpIdeProjectModel? Project { get; set; }
		public RunMenuItem? MenuItem { get; set; }
		public IDisposable? ProjectSubscription { get; set; }
	}
}
