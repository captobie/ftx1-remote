using Avalonia.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop;

/// The memory list window and the Scan and Skip buttons. The scan itself is Core's
/// (RigSession.MemoryScan.cs).
public partial class MainWindow
{
    private MemoryListStore? _memories;
    private MemoryListWindow? _memoryWindow;

    internal MemoryListWindow? MemoryWindow => _memoryWindow;
    internal MemoryListStore Memories => _memories!;

    /// A silent radio answers nothing: read then, every channel would look blank.
    private RigctldClient? MemoryClient => RadioUsable ? _session.Client : null;
    /// Directly, or through a hub.
    private bool RadioUsable => !_closing && _session.IsConnected && !_session.LinkLost && !_session.RigSilent;

    private void InitMemory(string dataFolder)
    {
        _memories = new MemoryListStore(Path.Combine(dataFolder, "memory-channels.json"));
        MemoryListButton.Click += (_, _) =>
        {
            if (_memoryWindow is null)
            {
                _memoryWindow = new MemoryListWindow(_session, _memories, () => RadioUsable, ReadMemories);
                _memoryWindow.Closed += (_, _) => _memoryWindow = null;
                _memoryWindow.Show(this);
            }
            _memoryWindow.Activate();
        };
        ScanButton.Click += async (_, _) =>
        {
            if (_session.State.MemoryScanActive)
            {
                await _session.StopMemoryScanFromButtonAsync();
                return;
            }
            ScanMenu().ShowAt(ScanButton);
        };
        _session.HubListsChanged += () => _memories.ShowHubs(_session.HubMemoryList);
        SkipButton.Click += async (_, _) => await _session.SkipMemoryScanChannelAsync();
        ShowMemory();
    }

    private void ReadMemories()
    {
        if (_session.Hub is not null)
        {
            _session.RefreshHubMemoryList();
        }
        else
        {
            _memories!.Refresh(() => MemoryClient);
        }
    }

    /// SUB first, as the boxes are.
    internal MenuFlyout ScanMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var sub in new[] { true, false })
        {
            var item = new MenuItem { Header = Loc.F("mainWindow.scanX", RigSession.SideName(sub)), IsEnabled = _session.CanStartMemoryScan(sub) };
            item.Click += async (_, _) => await _session.StartMemoryScanAsync(sub, up: true);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void ShowMemory()
    {
        var state = _session.State;
        var usable = RadioUsable;
        var active = usable && state.MemoryScanActive;
        ScanButton.Content = active ? Loc.F("mainWindow.stopX", RigSession.SideName(state.MemoryScanSub)) : Loc.S("mainWindow.scan");
        ScanButton.Classes.Set("accent", active);
        ScanButton.IsEnabled = active || (usable && (_session.CanStartMemoryScan(sub: false) || _session.CanStartMemoryScan(sub: true)));
        SkipButton.IsEnabled = active && state.MemoryScan == MemoryScanState.Paused;
        _memoryWindow?.Refresh();
    }

    private void StopMemory()
    {
        _memories?.Cancel();
        _memoryWindow?.Close();
    }
}
