using Godot;
using SharpIDE.Application.Features.Events;
using SharpIDE.Application.Features.Run;
using SharpIDE.Application.Features.SolutionDiscovery;

namespace SharpIDE.Godot.Features.Run;

public partial class RunPanel : Control
{
	private TabBar _tabBar = null!;
	private MarginContainer _tabsPanel = null!;

	[Export]
	public Texture2D RunningIcon { get; set; } = null!;

	[Inject] private readonly RunService _runService = null!;

	private PackedScene _runPanelTabScene = GD.Load<PackedScene>("res://Features/Run/RunPanelTab.tscn");
	public override void _Ready()
	{
		if (RunningIcon is null) throw new Exception("RunningIcon is null in RunPanel");
		_tabBar = GetNode<TabBar>("%TabBar");
		_tabBar.ClearTabs();
		_tabBar.TabClosePressed += OnTabBarTabClosePressed;
		_tabBar.TabClicked += OnTabBarTabClicked;
		_tabsPanel = GetNode<MarginContainer>("%TabsPanel");
		GlobalEvents.Instance.ProjectStartedRunning.Subscribe(async projectModel =>
		{
			await this.InvokeAsync(() => ProjectStartedRunning(projectModel));
		});
		GlobalEvents.Instance.ProjectStoppedRunning.Subscribe(async projectModel =>
		{
			await this.InvokeAsync(() => ProjectStoppedRunning(projectModel));
		});
	}

	private void OnTabBarTabClicked(long idx)
	{
		var children = _tabsPanel.GetChildren().OfType<RunPanelTab>().ToList();
		foreach (var child in children)
		{
			child.Visible = false;
		}

		var tab = children.Single(t => t.TabBarTab == idx);
		tab.Visible = true;
	}

	public void ProjectStartedRunning(SharpIdeProjectModel projectModel)
	{
		var existingRunPanelTab = _tabsPanel.GetChildren().OfType<RunPanelTab>().SingleOrDefault(s => s.Project == projectModel);
		if (existingRunPanelTab != null)
		{
			existingRunPanelTab.SetRunning(true);
			existingRunPanelTab.CloseWhenStopped = false;
			_tabBar.SetTabIcon(existingRunPanelTab.TabBarTab, RunningIcon);
			_tabBar.CurrentTab = existingRunPanelTab.TabBarTab;
			OnTabBarTabClicked(existingRunPanelTab.TabBarTab);
			existingRunPanelTab.ClearTerminal();
			existingRunPanelTab.StartProjectProcessIo();
			return;
		}

		var runPanelTab = _runPanelTabScene.Instantiate<RunPanelTab>();
		runPanelTab.Project = projectModel;
		_tabBar.AddTab(projectModel.Name.Value);
		var tabIdx = _tabBar.GetTabCount() - 1;
		runPanelTab.TabBarTab = tabIdx;
		_tabBar.SetTabIcon(runPanelTab.TabBarTab, RunningIcon);
		_tabBar.CurrentTab = runPanelTab.TabBarTab;
		_tabsPanel.AddChild(runPanelTab);
		runPanelTab.SetRunning(true);
		OnTabBarTabClicked(runPanelTab.TabBarTab);
		runPanelTab.StartProjectProcessIo();
	}

	public void ProjectStoppedRunning(SharpIdeProjectModel projectModel)
	{
		var runPanelTab = _tabsPanel.GetChildren().OfType<RunPanelTab>().SingleOrDefault(s => s.Project == projectModel);
		if (runPanelTab is null) return;
		runPanelTab.SetRunning(false);
		_tabBar.SetTabIcon(runPanelTab.TabBarTab, null);
		if (runPanelTab.CloseWhenStopped) RemoveTab(runPanelTab);
	}

	private void OnTabBarTabClosePressed(long idx)
	{
		var tab = _tabsPanel.GetChildren().OfType<RunPanelTab>().Single(t => t.TabBarTab == idx);
		if (tab.IsRunning is false)
		{
			RemoveTab(tab);
			return;
		}
		var terminateTask = TerminateProcessConfirmation.Show(this, tab.Project.Name.Value);
		_ = Task.GodotRun(async () =>
		{
			if (await terminateTask is false) return;
			var shouldCancel = await this.InvokeAsync(() =>
			{
				// The process may have exited while the dialog was open
				if (tab.IsRunning is false)
				{
					RemoveTab(tab);
					return false;
				}
				// Removed once the project has stopped, as RunService waits for the tab to finish reading the process output
				tab.CloseWhenStopped = true;
				return true;
			});
			if (shouldCancel) await _runService.CancelRunningProject(tab.Project);
		});
	}

	private void RemoveTab(RunPanelTab tab)
	{
		var removedIdx = tab.TabBarTab;
		_tabBar.RemoveTab(removedIdx);
		foreach (var other in _tabsPanel.GetChildren().OfType<RunPanelTab>().Where(t => t.TabBarTab > removedIdx))
		{
			other.TabBarTab--;
		}
		_tabsPanel.RemoveChild(tab);
		tab.QueueFree();
		if (_tabBar.GetTabCount() > 0) OnTabBarTabClicked(_tabBar.CurrentTab);
	}
}
