using System.Globalization;
using System.IO;
using System.Text;
using NulKastDeck.Models;

namespace NulKastDeck.Audio.EqEngines;

/// <summary>
/// Cross-platform system-wide EQ bridge:
/// - Windows: Live Equalizer APO sync (C:\Program Files\EqualizerAPO\config\nulkast_deck_eq.txt)
/// - Linux: Live PipeWire filter-chain parametric EQ config (~/.config/pipewire/pipewire.conf.d/99-nulkast-deck-eq.conf)
/// </summary>
public class EqualizerApoService
{
    private const string DefaultApoConfigDir = @"C:\Program Files\EqualizerAPO\config";
    private const string NulKastDeckIncludeFile = "nulkast_deck_eq.txt";
    private const string LinuxPipeWireEqFile = "99-nulkast-deck-eq.conf";

    private string _configDir;
    private DateTime _lastWriteTime = DateTime.MinValue;
    private readonly object _writeLock = new();

    public EqualizerApoService()
    {
        if (OperatingSystem.IsWindows())
        {
            if (Directory.Exists(DefaultApoConfigDir))
            {
                _configDir = DefaultApoConfigDir;
                IsApoInstalled = true;
            }
            else
            {
                _configDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EqualizerAPO_Export");
                Directory.CreateDirectory(_configDir);
                IsApoInstalled = false;
            }
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _configDir = Path.Combine(home, ".config", "pipewire", "pipewire.conf.d");
            try
            {
                Directory.CreateDirectory(_configDir);
                IsApoInstalled = true;
            }
            catch
            {
                _configDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PipeWire_EQ_Export");
                Directory.CreateDirectory(_configDir);
                IsApoInstalled = false;
            }
        }
    }

    public bool IsApoInstalled { get; private set; }
    public string ConfigDirectory => _configDir;
    public string ActiveIncludeFilePath => OperatingSystem.IsWindows()
        ? Path.Combine(_configDir, NulKastDeckIncludeFile)
        : Path.Combine(_configDir, LinuxPipeWireEqFile);
    public string StatusMessage { get; private set; } = "Ready";

    public string BuildApoConfigContent(
        bool isEnabled,
        double preampDb,
        double bassBoostDb,
        double trebleTiltDb,
        double globalQ,
        double balance,
        IReadOnlyList<EqBand> bands)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;

        sb.AppendLine("# NulKast-Deck Live System Equalizer Profile");
        sb.AppendLine($"# Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");

        if (!isEnabled)
        {
            sb.AppendLine("# Equalizer Bypassed");
            sb.AppendLine("Preamp: 0.0 dB");
            return sb.ToString();
        }

        sb.AppendLine(string.Format(inv, "Preamp: {0:0.00} dB", preampDb));

        if (Math.Abs(balance) > 0.01)
        {
            double leftAtten = balance > 0 ? -20.0 * Math.Log10(Math.Max(0.01, 1.0 - balance)) : 0.0;
            double rightAtten = balance < 0 ? -20.0 * Math.Log10(Math.Max(0.01, 1.0 + balance)) : 0.0;
            sb.AppendLine("Channel: L");
            sb.AppendLine(string.Format(inv, "Preamp: -{0:0.00} dB", leftAtten));
            sb.AppendLine("Channel: R");
            sb.AppendLine(string.Format(inv, "Preamp: -{0:0.00} dB", rightAtten));
            sb.AppendLine("Channel: all");
        }

        if (Math.Abs(bassBoostDb) > 0.05)
        {
            sb.AppendLine(string.Format(inv, "Filter 1: ON LSC Fc 75.0 Hz Gain {0:0.00} dB Q 0.75", bassBoostDb));
        }

        for (int i = 0; i < bands.Count; i++)
        {
            var b = bands[i];
            double q = Math.Clamp(b.QFactor * globalQ, 0.25, 10.0);
            string type = i == 0 ? "LSC" : i == bands.Count - 1 ? "HSC" : "PK";
            sb.AppendLine(string.Format(
                inv,
                "Filter {0}: ON {1} Fc {2:0.0} Hz Gain {3:0.00} dB Q {4:0.00}",
                i + 2, type, b.Frequency, b.GainDb, q));
        }

        if (Math.Abs(trebleTiltDb) > 0.05)
        {
            sb.AppendLine(string.Format(inv, "Filter 12: ON HSC Fc 6500.0 Hz Gain {0:0.00} dB Q 0.71", trebleTiltDb));
        }

        return sb.ToString();
    }

    public string BuildPipeWireFilterChainContent(
        bool isEnabled,
        double preampDb,
        double bassBoostDb,
        double trebleTiltDb,
        double globalQ,
        IReadOnlyList<EqBand> bands)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;

        sb.AppendLine("# NulKast-Deck PipeWire Parametric EQ Filter-Chain");
        sb.AppendLine($"# Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        sb.AppendLine("context.modules = [");
        sb.AppendLine("  { name = libpipewire-module-filter-chain");
        sb.AppendLine("    args = {");
        sb.AppendLine("      node.description = \"NulKast-Deck 10-Band Parametric EQ\"");
        sb.AppendLine("      media.name       = \"NulKast-Deck EQ\"");
        sb.AppendLine("      filter.graph = {");
        sb.AppendLine("        nodes = [");

        double effectivePreamp = isEnabled ? preampDb : 0.0;
        sb.AppendLine(string.Format(inv,
            "          {{ type = builtin name = eq_preamp label = bq_highshelf control = {{ \"Freq\" = 0.0 \"Q\" = 1.0 \"Gain\" = {0:0.00} }} }}",
            effectivePreamp));

        double subGain = isEnabled ? bassBoostDb : 0.0;
        sb.AppendLine(string.Format(inv,
            "          {{ type = builtin name = eq_sub label = bq_lowshelf control = {{ \"Freq\" = 75.0 \"Q\" = 0.75 \"Gain\" = {0:0.00} }} }}",
            subGain));

        for (int i = 0; i < bands.Count; i++)
        {
            var b = bands[i];
            double q = Math.Clamp(b.QFactor * globalQ, 0.25, 10.0);
            double gain = isEnabled ? b.GainDb : 0.0;
            string label = i == 0 ? "bq_lowshelf" : i == bands.Count - 1 ? "bq_highshelf" : "bq_peaking";
            sb.AppendLine(string.Format(inv,
                "          {{ type = builtin name = eq_band_{0} label = {1} control = {{ \"Freq\" = {2:0.0} \"Q\" = {3:0.00} \"Gain\" = {4:0.00} }} }}",
                i + 1, label, b.Frequency, q, gain));
        }

        double airGain = isEnabled ? trebleTiltDb : 0.0;
        sb.AppendLine(string.Format(inv,
            "          {{ type = builtin name = eq_air label = bq_highshelf control = {{ \"Freq\" = 6500.0 \"Q\" = 0.71 \"Gain\" = {0:0.00} }} }}",
            airGain));

        sb.AppendLine("        ]");
        sb.AppendLine("        links = [");
        sb.AppendLine("          { output = \"eq_preamp:Out\" input = \"eq_sub:In\" }");
        string prev = "eq_sub";
        for (int i = 0; i < bands.Count; i++)
        {
            string curr = $"eq_band_{i + 1}";
            sb.AppendLine($"          {{ output = \"{prev}:Out\" input = \"{curr}:In\" }}");
            prev = curr;
        }
        sb.AppendLine($"          {{ output = \"{prev}:Out\" input = \"eq_air:In\" }}");
        sb.AppendLine("        ]");
        sb.AppendLine("      }");
        sb.AppendLine("      audio.channels = 2");
        sb.AppendLine("      audio.position = [ FL FR ]");
        sb.AppendLine("      capture.props = { node.name = \"effect_input.nulkast_deck_eq\" media.class = Audio/Sink }");
        sb.AppendLine("      playback.props = { node.name = \"effect_output.nulkast_deck_eq\" node.passive = true }");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("]");

        return sb.ToString();
    }

    public bool SyncToApo(
        bool isEnabled,
        double preampDb,
        double bassBoostDb,
        double trebleTiltDb,
        double globalQ,
        double balance,
        IReadOnlyList<EqBand> bands,
        bool force = false)
    {
        lock (_writeLock)
        {
            if (!force && (DateTime.UtcNow - _lastWriteTime).TotalMilliseconds < 18)
                return true;

            try
            {
                Directory.CreateDirectory(_configDir);

                if (OperatingSystem.IsWindows())
                {
                    string content = BuildApoConfigContent(isEnabled, preampDb, bassBoostDb, trebleTiltDb, globalQ, balance, bands);
                    File.WriteAllText(ActiveIncludeFilePath, content, Encoding.UTF8);

                    string mainConfigPath = Path.Combine(_configDir, "config.txt");
                    string includeLine = $"Include: {NulKastDeckIncludeFile}";
                    if (File.Exists(mainConfigPath))
                    {
                        string existing = File.ReadAllText(mainConfigPath);
                        if (!existing.Contains(NulKastDeckIncludeFile, StringComparison.OrdinalIgnoreCase))
                        {
                            File.AppendAllText(mainConfigPath, Environment.NewLine + includeLine + Environment.NewLine);
                        }
                    }
                    else
                    {
                        File.WriteAllText(mainConfigPath, includeLine + Environment.NewLine, Encoding.UTF8);
                    }

                    _lastWriteTime = DateTime.UtcNow;
                    StatusMessage = IsApoInstalled
                        ? $"Equalizer APO Live ({_configDir})"
                        : $"Profile Saved ({ActiveIncludeFilePath})";
                }
                else
                {
                    string pwContent = BuildPipeWireFilterChainContent(isEnabled, preampDb, bassBoostDb, trebleTiltDb, globalQ, bands);
                    File.WriteAllText(ActiveIncludeFilePath, pwContent, Encoding.UTF8);
                    _lastWriteTime = DateTime.UtcNow;
                    StatusMessage = $"PipeWire EQ Config Synced ({ActiveIncludeFilePath})";
                }

                return true;
            }
            catch (UnauthorizedAccessException)
            {
                _configDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EQ_Export");
                Directory.CreateDirectory(_configDir);
                string content = OperatingSystem.IsWindows()
                    ? BuildApoConfigContent(isEnabled, preampDb, bassBoostDb, trebleTiltDb, globalQ, balance, bands)
                    : BuildPipeWireFilterChainContent(isEnabled, preampDb, bassBoostDb, trebleTiltDb, globalQ, bands);
                File.WriteAllText(ActiveIncludeFilePath, content, Encoding.UTF8);
                StatusMessage = "Saved to App Folder (elevated permissions needed for system config)";
                return false;
            }
            catch (Exception ex)
            {
                StatusMessage = $"EQ Sync Warning: {ex.Message}";
                return false;
            }
        }
    }
}
