using Godot;
using SharpIDE.Application.Features.Events;
using SharpIDE.Application.Features.Run;
using SharpIDE.Application.Features.SolutionDiscovery;
using SharpIDE.Godot.Features.Debug_.Tab;
using SharpIDE.Godot.Features.Run;

namespace SharpIDE.Godot.Features.Debug_;

public partial class DebugPanel : Control
{
	private TabBar _tabBar = null!;
	private MarginContainer _tabsPanel = null!;

	[Export]
	public Texture2D RunningIcon { get; set; } = null!;

	[Inject] private readonly RunService _runService = null!;

	private PackedScene _debugPanelTabScene = GD.Load<PackedScene>("res://Features/Debug_/Tab/DebugPanelTab.tscn");
	public override void _Ready()
	{
		if (RunningIcon is null) throw new Exception("RunningIcon is null in DebugPanel");
		_tabBar = GetNode<TabBar>("%TabBar");
		_tabBar.ClearTabs();
		_tabBar.TabClosePressed += OnTabBarTabClosePressed;
		_tabBar.TabClicked += OnTabBarTabClicked;
		_tabsPanel = GetNode<MarginContainer>("%TabsPanel");
		GlobalEvents.Instance.ProjectStartedDebugging.Subscribe(async projectModel =>
		{
			await this.InvokeAsync(() => ProjectStartedDebugging(projectModel));
		});
		GlobalEvents.Instance.ProjectStoppedDebugging.Subscribe(async projectModel =>
		{
			await this.InvokeAsync(() => ProjectStoppedDebugging(projectModel));
		});
	}

	private void OnTabBarTabClicked(long idx)
	{
		var children = _tabsPanel.GetChildren().OfType<DebugPanelTab>().ToList();
		foreach (var child in children)
		{
			child.Visible = false;
		}

		var tab = children.Single(t => t.TabBarTab == idx);
		tab.Visible = true;
		tab.ShowSelectedStackFrame();
	}

	public void ProjectStartedDebugging(SharpIdeProjectModel projectModel)
	{
		var existingRunPanelTab = _tabsPanel.GetChildren().OfType<DebugPanelTab>().SingleOrDefault(s => s.Project == projectModel);
		if (existingRunPanelTab != null)
		{
			existingRunPanelTab.IsRunning = true;
			existingRunPanelTab.CloseWhenStopped = false;
			_tabBar.SetTabIcon(existingRunPanelTab.TabBarTab, RunningIcon);
			_tabBar.CurrentTab = existingRunPanelTab.TabBarTab;
			OnTabBarTabClicked(existingRunPanelTab.TabBarTab);
			existingRunPanelTab.ClearTerminal();
			existingRunPanelTab.StartProjectProcessIo();
			return;
		}

		var debugPanelTab = _debugPanelTabScene.Instantiate<DebugPanelTab>();
		debugPanelTab.Project = projectModel;
		debugPanelTab.IsRunning = true;
		_tabBar.AddTab(projectModel.Name.Value);
		var tabIdx = _tabBar.GetTabCount() - 1;
		debugPanelTab.TabBarTab = tabIdx;
		_tabBar.SetTabIcon(debugPanelTab.TabBarTab, RunningIcon);
		_tabBar.CurrentTab = debugPanelTab.TabBarTab;
		_tabsPanel.AddChild(debugPanelTab);
		OnTabBarTabClicked(debugPanelTab.TabBarTab);
		debugPanelTab.StartProjectProcessIo();
	}

	public void ProjectStoppedDebugging(SharpIdeProjectModel projectModel)
	{
		var debugPanelTab = _tabsPanel.GetChildren().OfType<DebugPanelTab>().SingleOrDefault(s => s.Project == projectModel);
		if (debugPanelTab is null) return;
		debugPanelTab.IsRunning = false;
		_tabBar.SetTabIcon(debugPanelTab.TabBarTab, null);
		if (debugPanelTab.CloseWhenStopped) RemoveTab(debugPanelTab);
	}

	private void OnTabBarTabClosePressed(long idx)
	{
		var tab = _tabsPanel.GetChildren().OfType<DebugPanelTab>().Single(t => t.TabBarTab == idx);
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

	private void RemoveTab(DebugPanelTab tab)
	{
		var removedIdx = tab.TabBarTab;
		_tabBar.RemoveTab(removedIdx);
		foreach (var other in _tabsPanel.GetChildren().OfType<DebugPanelTab>().Where(t => t.TabBarTab > removedIdx))
		{
			other.TabBarTab--;
		}
		_tabsPanel.RemoveChild(tab);
		tab.QueueFree();
		if (_tabBar.GetTabCount() > 0) OnTabBarTabClicked(_tabBar.CurrentTab);
	}
}
