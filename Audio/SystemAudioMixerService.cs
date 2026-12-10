using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NulKastDeck.Audio.EqEngines;

namespace NulKastDeck.Audio;

public class AppAudioSessionViewModel : INotifyPropertyChanged
{
    private readonly AudioSessionControl? _winSession;
    private readonly int? _linuxSinkInputId;
    private float _volume;
    private bool _isMuted;
    private float _peakLevel;

    // Windows WASAPI session constructor
    public AppAudioSessionViewModel(AudioSessionControl session, int processId, string displayName)
    {
        _winSession = session;
        ProcessId = processId;
        DisplayName = displayName;
        try
        {
            _volume = Math.Clamp(_winSession.SimpleAudioVolume.Volume * 100f, 0f, 100f);
            _isMuted = _winSession.SimpleAudioVolume.Mute;
        }
        catch
        {
            _volume = 100f;
        }
    }

    // Linux PipeWire/PulseAudio sink-input constructor
    public AppAudioSessionViewModel(int sinkInputId, int processId, string displayName, float volumePercent, bool isMuted)
    {
        _linuxSinkInputId = sinkInputId;
        ProcessId = processId;
        DisplayName = displayName;
        _volume = Math.Clamp(volumePercent, 0f, 100f);
        _isMuted = isMuted;
    }

    public int ProcessId { get; }
    public string DisplayName { get; }

    public float Volume
    {
        get => _volume;
        set
        {
            float clamped = Math.Clamp(value, 0f, 100f);
            if (Math.Abs(_volume - clamped) > 0.1f)
            {
                _volume = clamped;
                try
                {
                    if (_winSession != null)
                        _winSession.SimpleAudioVolume.Volume = _volume / 100f;
                    else if (_linuxSinkInputId.HasValue)
                        SystemAudioMixerService.RunShellFireAndForget("pactl", $"set-sink-input-volume {_linuxSinkInputId.Value} {(int)Math.Round(_volume)}%");
                }
                catch { }
                OnPropertyChanged();
                OnPropertyChanged(nameof(VolumeText));
            }
        }
    }

    public string VolumeText => $"{_volume:0}%";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted != value)
            {
                _isMuted = value;
                try
                {
                    if (_winSession != null)
                        _winSession.SimpleAudioVolume.Mute = _isMuted;
                    else if (_linuxSinkInputId.HasValue)
                        SystemAudioMixerService.RunShellFireAndForget("pactl", $"set-sink-input-mute {_linuxSinkInputId.Value} {(_isMuted ? "1" : "0")}");
                }
                catch { }
                OnPropertyChanged();
            }
        }
    }

    public float PeakLevel
    {
        get => _peakLevel;
        set
        {
            if (Math.Abs(_peakLevel - value) > 0.005f)
            {
                _peakLevel = value;
                OnPropertyChanged();
            }
        }
    }

    public void RefreshLiveMetrics()
    {
        if (_winSession == null) return;
        try
        {
            PeakLevel = Math.Clamp(_winSession.AudioMeterInformation.MasterPeakValue, 0f, 1f);
            float sysVol = _winSession.SimpleAudioVolume.Volume * 100f;
            if (Math.Abs(sysVol - _volume) > 1.0f)
            {
                _volume = sysVol;
                OnPropertyChanged(nameof(Volume));
                OnPropertyChanged(nameof(VolumeText));
            }
            bool sysMute = _winSession.SimpleAudioVolume.Mute;
            if (sysMute != _isMuted)
            {
                _isMuted = sysMute;
                OnPropertyChanged(nameof(IsMuted));
            }
        }
        catch { }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class SystemAudioMixerService : IDisposable
{
    private readonly MMDeviceEnumerator? _enumerator;
    private MMDevice? _activeRenderDevice;
    private string _linuxActiveSink = "@DEFAULT_SINK@";
    private string _linuxActiveSinkName = "Default Audio Sink (PipeWire/PulseAudio)";

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    private const byte VK_MEDIA_PREV_TRACK = 0xB1;
    private const byte VK_MEDIA_STOP = 0xB2;
    private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    public SystemAudioMixerService()
    {
        if (OperatingSystem.IsWindows())
        {
            try { _enumerator = new MMDeviceEnumerator(); } catch { }
        }
        RefreshDefaultDevice();
    }

    public string ActiveDeviceName => OperatingSystem.IsWindows()
        ? (_activeRenderDevice?.FriendlyName ?? "No Output Device")
        : _linuxActiveSinkName;

    public string ActiveLinuxSinkId => _linuxActiveSink;

    public void RefreshDefaultDevice(string? deviceId = null)
    {
        if (OperatingSystem.IsWindows() && _enumerator != null)
        {
            try
            {
                _activeRenderDevice?.Dispose();
                _activeRenderDevice = !string.IsNullOrWhiteSpace(deviceId)
                    ? _enumerator.GetDevice(deviceId)
                    : _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            catch
            {
                _activeRenderDevice = null;
            }
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                _linuxActiveSink = deviceId;
                _linuxActiveSinkName = deviceId;
            }
            else
            {
                string def = RunShellCapture("pactl", "get-default-sink").Trim();
                _linuxActiveSink = string.IsNullOrWhiteSpace(def) ? "@DEFAULT_SINK@" : def;
                _linuxActiveSinkName = string.IsNullOrWhiteSpace(def) ? "Default Sink (PipeWire/Pulse)" : def;
            }
        }
    }

    public MMDevice? GetDeviceById(string? id, DataFlow flow = DataFlow.Render)
    {
        if (!OperatingSystem.IsWindows() || _enumerator == null)
            return null;

        try
        {
            if (!string.IsNullOrWhiteSpace(id))
                return _enumerator.GetDevice(id);
            return _enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        }
        catch
        {
            return null;
        }
    }

    public List<AudioDeviceItem> GetOutputDevices()
    {
        var list = new List<AudioDeviceItem>();

        if (OperatingSystem.IsWindows() && _enumerator != null)
        {
            try
            {
                string? defaultId = null;
                try { defaultId = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)?.ID; } catch { }

                foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    list.Add(new AudioDeviceItem
                    {
                        Id = dev.ID,
                        Name = dev.FriendlyName,
                        IsLoopback = false,
                        IsDefault = dev.ID == defaultId
                    });
                }
            }
            catch { }
            return list;
        }

        if (OperatingSystem.IsLinux())
        {
            string defSink = RunShellCapture("pactl", "get-default-sink").Trim();
            string raw = RunShellCapture("pactl", "list short sinks");
            foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 2)
                {
                    string name = parts[1].Trim();
                    list.Add(new AudioDeviceItem
                    {
                        Id = name,
                        Name = name,
                        IsLoopback = false,
                        IsDefault = name == defSink
                    });
                }
            }

            if (list.Count == 0)
            {
                list.Add(new AudioDeviceItem
                {
                    Id = "@DEFAULT_SINK@",
                    Name = "System Default Output (PipeWire/PulseAudio)",
                    IsDefault = true
                });
            }
        }

        return list;
    }

    public List<AudioDeviceItem> GetInputAndLoopbackDevices()
    {
        var list = new List<AudioDeviceItem>();

        if (OperatingSystem.IsWindows() && _enumerator != null)
        {
            try
            {
                foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    list.Add(new AudioDeviceItem
                    {
                        Id = dev.ID,
                        Name = $"[Input] {dev.FriendlyName}",
                        IsLoopback = false
                    });
                }
                foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    list.Add(new AudioDeviceItem
                    {
                        Id = dev.ID,
                        Name = $"[Loopback] {dev.FriendlyName}",
                        IsLoopback = true
                    });
                }
            }
            catch { }
            return list;
        }

        if (OperatingSystem.IsLinux())
        {
            string raw = RunShellCapture("pactl", "list short sources");
            foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length >= 2)
                {
                    string name = parts[1].Trim();
                    bool isMon = name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase);
                    list.Add(new AudioDeviceItem
                    {
                        Id = name,
                        Name = isMon ? $"[Monitor] {name}" : $"[Input] {name}",
                        IsLoopback = isMon
                    });
                }
            }

            if (list.Count == 0)
            {
                list.Add(new AudioDeviceItem
                {
                    Id = "@DEFAULT_MONITOR@",
                    Name = "[Monitor] Default System Monitor",
                    IsLoopback = true
                });
            }
        }

        return list;
    }

    public float GetMasterVolumePercent()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (_activeRenderDevice != null)
                    return _activeRenderDevice.AudioEndpointVolume.MasterVolumeLevelScalar * 100f;
            }
            catch { }
            return 80f;
        }

        if (OperatingSystem.IsLinux())
        {
            string outStr = RunShellCapture("pactl", $"get-sink-volume {_linuxActiveSink}");
            var m = Regex.Match(outStr, @"(\d+)%");
            if (m.Success && float.TryParse(m.Groups[1].Value, out float pct))
                return Math.Clamp(pct, 0f, 100f);
        }

        return 80f;
    }

    public void SetMasterVolumePercent(float percent)
    {
        float clamped = Math.Clamp(percent, 0f, 100f);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (_activeRenderDevice != null)
                    _activeRenderDevice.AudioEndpointVolume.MasterVolumeLevelScalar = clamped / 100f;
            }
            catch { }
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            RunShellFireAndForget("pactl", $"set-sink-volume {_linuxActiveSink} {(int)Math.Round(clamped)}%");
        }
    }

    public bool GetMasterMute()
    {
        if (OperatingSystem.IsWindows())
        {
            try { return _activeRenderDevice?.AudioEndpointVolume.Mute ?? false; }
            catch { return false; }
        }

        if (OperatingSystem.IsLinux())
        {
            string outStr = RunShellCapture("pactl", $"get-sink-mute {_linuxActiveSink}");
            return outStr.Contains("yes", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public void SetMasterMute(bool mute)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (_activeRenderDevice != null)
                    _activeRenderDevice.AudioEndpointVolume.Mute = mute;
            }
            catch { }
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            RunShellFireAndForget("pactl", $"set-sink-mute {_linuxActiveSink} {(mute ? "1" : "0")}");
        }
    }

    public List<AppAudioSessionViewModel> GetActiveAppSessions(out string detectedNowPlaying)
    {
        detectedNowPlaying = string.Empty;
        var results = new List<AppAudioSessionViewModel>();

        if (OperatingSystem.IsWindows())
        {
            if (_activeRenderDevice == null)
                return results;

            try
            {
                var sessions = _activeRenderDevice.AudioSessionManager.Sessions;
                var seenPids = new HashSet<int>();

                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    int pid = (int)s.GetProcessID;

                    if (s.IsSystemSoundsSession)
                    {
                        results.Add(new AppAudioSessionViewModel(s, 0, "System Sounds"));
                        continue;
                    }

                    if (pid <= 0 || seenPids.Contains(pid))
                        continue;

                    string label = s.DisplayName;
                    try
                    {
                        using var proc = Process.GetProcessById(pid);
                        string windowTitle = proc.MainWindowTitle;
                        if (string.IsNullOrWhiteSpace(label) || label.StartsWith("@"))
                        {
                            label = string.IsNullOrWhiteSpace(windowTitle)
                                ? FormatProcessName(proc.ProcessName)
                                : $"{FormatProcessName(proc.ProcessName)} — {Truncate(windowTitle, 32)}";
                        }

                        if (string.IsNullOrWhiteSpace(detectedNowPlaying) &&
                            !string.IsNullOrWhiteSpace(windowTitle) &&
                            IsMediaProcess(proc.ProcessName))
                        {
                            detectedNowPlaying = $"{FormatProcessName(proc.ProcessName)}: {windowTitle}";
                        }
                    }
                    catch
                    {
                        if (string.IsNullOrWhiteSpace(label))
                            continue;
                    }

                    seenPids.Add(pid);
                    results.Add(new AppAudioSessionViewModel(s, pid, label));
                }
            }
            catch { }

            return results;
        }

        if (OperatingSystem.IsLinux())
        {
            string raw = RunShellCapture("pactl", "list sink-inputs");
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var blocks = Regex.Split(raw, @"(?=Sink Input #\d+)");
                foreach (var block in blocks)
                {
                    var idMatch = Regex.Match(block, @"Sink Input #(\d+)");
                    if (!idMatch.Success) continue;
                    int sinkInputId = int.Parse(idMatch.Groups[1].Value);

                    var nameMatch = Regex.Match(block, @"application\.name\s*=\s*""([^""]+)""");
                    var mediaMatch = Regex.Match(block, @"media\.name\s*=\s*""([^""]+)""");
                    var pidMatch = Regex.Match(block, @"application\.process\.id\s*=\s*""(\d+)""");
                    var volMatch = Regex.Match(block, @"Volume:.*?(\d+)%");
                    bool muted = Regex.IsMatch(block, @"Mute:\s*yes", RegexOptions.IgnoreCase);

                    string appName = nameMatch.Success ? nameMatch.Groups[1].Value : $"Stream #{sinkInputId}";
                    string mediaName = mediaMatch.Success ? mediaMatch.Groups[1].Value : "";
                    int pid = pidMatch.Success && int.TryParse(pidMatch.Groups[1].Value, out int p) ? p : 0;
                    float vol = volMatch.Success && float.TryParse(volMatch.Groups[1].Value, out float v) ? v : 100f;

                    string display = string.IsNullOrWhiteSpace(mediaName) || mediaName == appName
                        ? appName
                        : $"{appName} — {Truncate(mediaName, 28)}";

                    results.Add(new AppAudioSessionViewModel(sinkInputId, pid, display, vol, muted));
                }
            }

            string mpris = RunShellCapture("playerctl", "metadata --format \"{{artist}} - {{title}}\"").Trim();
            if (!string.IsNullOrWhiteSpace(mpris) && mpris != "-")
                detectedNowPlaying = mpris;
        }

        return results;
    }

    public void SendMediaPlayPause()
    {
        if (OperatingSystem.IsWindows()) SendMediaKey(VK_MEDIA_PLAY_PAUSE);
        else RunShellFireAndForget("playerctl", "play-pause");
    }

    public void SendMediaNext()
    {
        if (OperatingSystem.IsWindows()) SendMediaKey(VK_MEDIA_NEXT_TRACK);
        else RunShellFireAndForget("playerctl", "next");
    }

    public void SendMediaPrevious()
    {
        if (OperatingSystem.IsWindows()) SendMediaKey(VK_MEDIA_PREV_TRACK);
        else RunShellFireAndForget("playerctl", "previous");
    }

    public void SendMediaStop()
    {
        if (OperatingSystem.IsWindows()) SendMediaKey(VK_MEDIA_STOP);
        else RunShellFireAndForget("playerctl", "stop");
    }

    private static void SendMediaKey(byte vk)
    {
        try
        {
            keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
        catch { }
    }

    internal static string RunShellCapture(string fileName, string args)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc == null) return string.Empty;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(1000);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static void RunShellFireAndForget(string fileName, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }

    private static bool IsMediaProcess(string procName)
    {
        string n = procName.ToLowerInvariant();
        return n.Contains("spotify") || n.Contains("chrome") || n.Contains("msedge") ||
               n.Contains("firefox") || n.Contains("vlc") || n.Contains("foobar") ||
               n.Contains("musicbee") || n.Contains("itunes") || n.Contains("aimp") ||
               n.Contains("winamp") || n.Contains("tidal") || n.Contains("wmplayer");
    }

    private static string FormatProcessName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Application";
        return char.ToUpperInvariant(raw[0]) + raw[1..];
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    public void Dispose()
    {
        _activeRenderDevice?.Dispose();
        _enumerator?.Dispose();
    }
}
