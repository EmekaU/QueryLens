using CommunityToolkit.Mvvm.ComponentModel;

namespace QueryLens.Desktop.ViewModels;

/// <summary>One of the tabs across the top of the window. It loads only while it is on screen.</summary>
public abstract class PageViewModel(Workspace workspace) : ObservableObject
{
    public Workspace Workspace { get; } = workspace;
    public bool IsShown { get; private set; }
    public virtual string Description => "";
    /// <summary>Read when opened or asked for, not on the refresh timer.</summary>
    public virtual bool IsOnDemand => false;
    public virtual bool CanRefresh => Workspace.CanRun;

    public void Enter() { IsShown = true; Show(); }
    public void Leave() => IsShown = false;

    /// <summary>Loads what is on screen.</summary>
    protected virtual void Show() { }
    public virtual Task RefreshAsync(bool force) => Task.CompletedTask;
    /// <summary>Every 30 seconds, for pages that read saved history.</summary>
    public virtual void Tick() { }
    /// <summary>Drops everything collected.</summary>
    public virtual void Clear() { }

    protected bool IsVisible => IsShown && Workspace.CanRun;

    protected void Raise(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }
}
