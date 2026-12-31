using System.Globalization;
using System.Text.RegularExpressions;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Tests.RigRecording;

/// An FTX-1 as rigctld ("-m 1051 -o") presents it, for the rig recordings:
/// the Swift Demo Mode rig (Sources/FTX1Core/Simulator/SimulatedRig.swift,
/// the source of truth for what the rig does) without its signals and
/// clock. Nothing changes by itself: a scan only pauses, and a keyer message
/// only ends, when a scenario says so, so a recording comes out the same
/// every time.
internal sealed class FakeRig
{
    private sealed class Receiver
    {
        public long VfoHz;
        public char VfoMode;
        public bool Memory;
        public int Channel;
    }

    private sealed record Channel(long Hz, char Mode, int Tone, int Shift, string Tag);

    private readonly object _lock = new();
    public int Model { get; set; } = 1051;
    private Receiver[] _receivers =
    [
        new() { VfoHz = 14_047_500, VfoMode = '3', Channel = 9 },
        new() { VfoHz = 144_390_000, VfoMode = '4', Channel = 4 },
    ];

    private readonly SortedDictionary<int, Channel> _channels = new()
    {
        [1] = new(146_520_000, '4', 0, 0, "2M CALL"),
        [2] = new(146_940_000, '4', 2, 2, "DEMO RPT"),
        [4] = new(144_390_000, '4', 0, 0, "APRS"),
        [7] = new(445_925_000, 'H', 0, 0, "C4FM SIMPLX"),
        [9] = new(14_047_500, '3', 0, 0, "CW BEACON"),
        [12] = new(7_200_000, '1', 0, 0, "40M SSB"),
    };

    /// Raw settings with a fixed width: the answer's value after the prefix.
    private readonly Dictionary<string, string> _registers = new()
    {
        ["BI"] = "1", ["KR"] = "1", ["KS"] = "020", ["KP"] = "40", ["SD"] = "05", ["CS"] = "0",
        ["ML0"] = "000", ["ML1"] = "050", ["RA0"] = "0", ["PA0"] = "0", ["PA1"] = "0", ["PA2"] = "0",
        ["AC"] = "100", ["DA"] = "00101010",
        ["SS01"] = "20000", ["SS02"] = "10000", ["SS03"] = "00000", ["SS04"] = "+00.0",
        ["MG"] = "050", ["AO"] = "050", ["VX"] = "0", ["VG"] = "050", ["VD"] = "05", ["BC0"] = "0",
        ["GT0"] = "2", ["PR0"] = "0", ["PR1"] = "0", ["PL"] = "050", ["NL0"] = "005", ["RL0"] = "05",
        ["CT0"] = "0", ["CT1"] = "0", ["CN00"] = "008", ["CN01"] = "000", ["OS0"] = "0", ["TS"] = "0",
        ["ST"] = "0", ["FR"] = "00", ["MX"] = "0", ["LM0"] = "1", ["LM1"] = "0", ["LK"] = "0", ["FN"] = "0",
        ["IS0"] = "0+0000", ["IS1"] = "0+0000",
        ["BP00"] = "000", ["BP01"] = "150", ["BP10"] = "000", ["BP11"] = "150",
        ["CO00"] = "0000", ["CO01"] = "1000", ["CO02"] = "0000", ["CO03"] = "0025",
        ["CO10"] = "0000", ["CO11"] = "1000", ["CO12"] = "0000", ["CO13"] = "0025",
        ["NA0"] = "0", ["NA1"] = "0",
        ["CF000"] = "00000", ["CF001"] = "+0000", ["CF100"] = "00000", ["CF101"] = "+0000",
    };

    private readonly Dictionary<string, string> _widths = new();
    private readonly Dictionary<string, string> _menu = DefaultMenu();
    private readonly Dictionary<int, string> _keyerMemories = new() { [1] = "CQ DE DEMO", [2] = "", [3] = "", [4] = "", [5] = "" };
    private int _activeSide;
    private long? _splitTxHz;
    private double _rfPower = 0.05;
    private bool _ptt;
    private bool _keyerSending;
    private int _scan;
    private string _lastScanCommand = "00";

    /// Commands this rig doesn't know. A scenario that meets one would record
    /// a made-up answer, so the recorder fails on them.
    public SortedSet<string> Unknown { get; } = new(StringComparer.Ordinal);

    // What a scenario does at the radio itself.

    public void FrontPanel(string action)
    {
        lock (_lock)
        {
            switch (action)
            {
                case "swap": (_receivers[0], _receivers[1]) = (_receivers[1], _receivers[0]); break;
                case "main c4fm": _receivers[0].VfoMode = 'H'; break;
                case "main fm": _receivers[0].VfoMode = '4'; break;
                case "main usb": _receivers[0].VfoMode = '2'; break;
                case "main lsb": _receivers[0].VfoMode = '1'; break;
                case "main cw": _receivers[0].VfoMode = '3'; break;
                case "main memory": _receivers[0].Memory = true; break;
                case "sub memory": _receivers[1].Memory = true; break;
                case "tx sub": _activeSide = 1; break;
                case "single receive": _registers["FR"] = "01"; break;
                case "split": SetSplit(true); break;
                case "key": _ptt = true; break;
                case "unkey": _ptt = false; break;
                case "scan pauses": _scan = 2; break;
                case "scan stops": _scan = 0; break;
                case "scan sub": StartScan(1, 1); break;
                case "keyer finishes": _keyerSending = false; break;
                default: throw new ArgumentException($"unknown front-panel action '{action}'");
            }
        }
    }

    public bool IsScanning
    {
        get
        {
            lock (_lock)
            {
                return _scan == 1;
            }
        }
    }

    private bool Transmitting => _ptt || _keyerSending || _registers["MX"] == "1";

    /// The reply to one request line, as rigctld writes it.
    public string Handle(string line)
    {
        lock (_lock)
        {
            if (Regex.Match(line, @"^W (.*?);\s*(;|0)?\s*$") is { Success: true } raw)
            {
                var body = raw.Groups[1].Value;
                if (raw.Groups[2].Value == "0")
                {
                    // Applied or refused, rigctld answers the same.
                    Set(body);
                    return "\0";
                }
                return (Read(body) ?? NotKnown(body)) + "\0";
            }
            if (line.StartsWith("w KM", StringComparison.Ordinal) && line.EndsWith(';'))
            {
                // No reply to an accepted write; the read that follows answers.
                _keyerMemories[line[4] - '0'] = line[5..^1];
                return "";
            }
            if (Regex.Match(line, @"^w (EX\d{6}.*);$") is { Success: true } text)
            {
                Set(text.Groups[1].Value);
                return "";
            }
            if (line == "\\dump_caps")
            {
                return $"Caps dump for model: {Model}\nModel name:\tFTX-1\nMfg name:\tYaesu\n";
            }
            return Verb(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)) ?? NotKnown(line);
        }
    }

    private string NotKnown(string request)
    {
        Unknown.Add(request);
        return "?;";
    }

    private (long Hz, char Mode) Effective(int side)
    {
        var r = _receivers[side];
        return r.Memory && _channels.TryGetValue(r.Channel, out var c) ? (c.Hz, c.Mode) : (r.VfoHz, r.VfoMode);
    }

    private long SecondaryHz => _splitTxHz ?? Effective(1).Hz;

    private string? Verb(string[] words)
    {
        if (words.Length < 2)
        {
            return null;
        }
        var side = words[1] switch { "Main" => 0, "Sub" => 1, _ => _activeSide };
        switch (words[0])
        {
            case "f":
                return $"{(side == 1 ? SecondaryHz : Effective(0).Hz)}\n";
            case "F":
                var hz = long.Parse(words[2], CultureInfo.InvariantCulture);
                if (side == 1 && _splitTxHz is not null)
                {
                    _splitTxHz = hz;
                }
                else if (_receivers[side].Memory)
                {
                    return "RPRT -9\n";
                }
                else
                {
                    _receivers[side].VfoHz = hz;
                }
                return "RPRT 0\n";
            case "t":
                return _keyerSending && !_ptt ? "3\n" : Transmitting ? "1\n" : "0\n";
            case "T":
                _ptt = words[2] != "0";
                return "RPRT 0\n";
            case "L" when words[2] == "RFPOWER":
                _rfPower = double.Parse(words[3], CultureInfo.InvariantCulture);
                return "RPRT 0\n";
            case "l":
                double? level = words[2] switch
                {
                    "STRENGTH" => -20,
                    "RFPOWER" => _rfPower,
                    "SWR" => Transmitting ? 1.25 : 1.0,
                    "RFPOWER_METER_WATTS" => Transmitting ? _rfPower * 100 : 0,
                    _ => null,
                };
                return level is { } value ? value.ToString("F6", CultureInfo.InvariantCulture) + "\n" : null;
            default:
                return null;
        }
    }

    private string? Read(string body)
    {
        int Side() => body[2] - '0';
        switch (body)
        {
            case "FA":
                var clarifier = _registers["CF000"][0] == '1' ? int.Parse(_registers["CF001"], CultureInfo.InvariantCulture) : 0;
                return $"FA{Effective(0).Hz + clarifier:000000000};";
            case "FB": return $"FB{SecondaryHz:000000000};";
            case "MD0" or "MD1": return $"{body}{Effective(Side()).Mode};";
            case "FT" or "VS": return $"{body}{_activeSide};";
            case "SC": return $"SC{_lastScanCommand};";
            // P2 HI-SWR, P3 message/record, P4 TX, P6 tuning, P7 scan, P8 squelch.
            case "RI0": return $"RI000{(Transmitting ? 1 : 0)}00{_scan}0;";
            case "VM0" or "VM1": return $"{body}{(_receivers[Side()].Memory ? "11" : "00")};";
            case "MC0" or "MC1": return $"{body}{_receivers[Side()].Channel:00000};";
            case "SH0" or "SH1": return $"{body}{Width(Side())};";
            case "IF" or "OI":
                var s = body == "IF" ? 0 : 1;
                var channel = _receivers[s].Memory ? _receivers[s].Channel : 0;
                return $"{body}{channel:00000}{Effective(s).Hz:000000000}{_registers[$"CF{s}01"]}{_registers[$"CF{s}00"][..2]}{Effective(s).Mode}00000;";
        }
        if (Regex.Match(body, @"^M([RT])(\d{5})$") is { Success: true } memory)
        {
            var number = int.Parse(memory.Groups[2].Value, CultureInfo.InvariantCulture);
            return !_channels.TryGetValue(number, out var c) ? "?;"
                : memory.Groups[1].Value == "T" ? $"{body}{c.Tag.PadRight(12)};"
                : $"MR{number:00000}{c.Hz:000000000}+000000{c.Mode}1{c.Tone}00{c.Shift};";
        }
        if (Regex.IsMatch(body, @"^KM[1-5]$"))
        {
            return $"{body}{_keyerMemories[body[2] - '0']}}};";
        }
        if (Regex.IsMatch(body, @"^RM[1-8]$"))
        {
            return $"{body}{(Transmitting ? 60 : 0):000}000;";
        }
        if (body.StartsWith("EX", StringComparison.Ordinal))
        {
            return _menu.TryGetValue(body[2..], out var item) ? $"{body}{item};" : null;
        }
        // The real rig doesn't answer these two in C4FM or CW (CLAUDE.md).
        if (body == "MG" && Effective(0).Mode is '3' or '7')
        {
            return "?;";
        }
        return _registers.TryGetValue(body, out var register) ? $"{body}{register};" : null;
    }

    private void Set(string body)
    {
        int Side() => body[2] - '0';
        if (body == "SV")
        {
            if (_splitTxHz is { } tx && !_receivers[0].Memory)
            {
                (_splitTxHz, _receivers[0].VfoHz) = (_receivers[0].VfoHz, tx);
            }
            else
            {
                (_receivers[0], _receivers[1]) = (_receivers[1], _receivers[0]);
            }
        }
        else if (body is "ST0" or "ST1")
        {
            SetSplit(body == "ST1");
        }
        else if (Regex.IsMatch(body, "^MD[01].$"))
        {
            if (!_receivers[Side()].Memory)
            {
                _receivers[Side()].VfoMode = body[3];
            }
        }
        else if (Regex.IsMatch(body, "^(FT|VS)[01]$"))
        {
            _activeSide = body[2] - '0';
        }
        else if (Regex.IsMatch(body, "^SC[01][012]$"))
        {
            StartScan(Side(), body[3] - '0');
        }
        else if (Regex.IsMatch(body, @"^VM[01]\d\d$"))
        {
            SetMemoryMode(Side(), body.EndsWith("11", StringComparison.Ordinal));
        }
        else if (Regex.IsMatch(body, @"^MC[01]\d{5}$"))
        {
            var number = int.Parse(body[3..], CultureInfo.InvariantCulture);
            if (_channels.ContainsKey(number))
            {
                _receivers[Side()].Channel = number;
            }
        }
        else if (body is "CH0" or "CH1")
        {
            Step(_activeSide, body == "CH0");
        }
        else if (Regex.IsMatch(body, "^KY0[0-5]$"))
        {
            // Only with BK-IN on, and only in CW on the transmitting side.
            _keyerSending = body != "KY00" && _registers["BI"] == "1" && Effective(_activeSide).Mode is '3' or '7';
        }
        else if (Regex.IsMatch(body, @"^SH[01]\d{3}$"))
        {
            _widths[$"{body[2]}{Effective(Side()).Mode}"] = body[3..];
        }
        else if (Regex.IsMatch(body, @"^EX\d{6}."))
        {
            _menu[body[2..8]] = body[8..];
        }
        else if (body == "AC103")
        {
            _registers["AC"] = "101";
        }
        else if (Regex.IsMatch(body, "^(KY1[0-5]|ZI[01]?)$") || body.StartsWith("CF1", StringComparison.Ordinal))
        {
            // Taken with nothing to model, or (SUB's clarifier) refused.
        }
        else if (_registers.Keys.Where(k => body.StartsWith(k, StringComparison.Ordinal)
                     && body.Length == k.Length + _registers[k].Length).MaxBy(k => k.Length) is { } register)
        {
            _registers[register] = body[register.Length..];
        }
        else
        {
            Unknown.Add(body);
        }
    }

    private void SetSplit(bool on)
    {
        _registers["ST"] = on ? "1" : "0";
        _registers["FR"] = on ? "01" : "00";
        _splitTxHz = on ? _splitTxHz ?? Effective(0).Hz : null;
    }

    private void StartScan(int side, int direction)
    {
        _lastScanCommand = $"{side}{direction}";
        if (direction == 0)
        {
            _scan = 0;
        }
        else if (_receivers[side].Memory)
        {
            if (_scan == 2)
            {
                Step(side, direction == 1);
            }
            _scan = 1;
            _activeSide = side;
        }
    }

    private void SetMemoryMode(int side, bool memory)
    {
        // SUB leaves Memory only while it's the selected side.
        if (side == 1 && !memory && _activeSide != 1)
        {
            return;
        }
        var r = _receivers[side];
        if (side == 0 && r.Memory && !memory)
        {
            // "VM000" leaves MAIN parked on the channel's values.
            (r.VfoHz, r.VfoMode) = Effective(0);
        }
        r.Memory = memory;
    }

    private void Step(int side, bool up)
    {
        var numbers = _channels.Keys.ToList();
        var index = numbers.IndexOf(_receivers[side].Channel) + (up ? 1 : -1);
        _receivers[side].Channel = numbers[(index + numbers.Count) % numbers.Count];
    }

    private string Width(int side)
    {
        var mode = Effective(side).Mode;
        return _widths.TryGetValue($"{side}{mode}", out var width) ? width
            : mode switch { '1' or '2' => "013", '3' or '7' or '6' or '9' => "010", '8' or 'C' or 'E' => "017", '5' or 'D' => "002", _ => "003" };
    }

    /// Every Deep Settings item at its first value; the ones that hold text
    /// or are actions stay unknown, as nothing here should touch them.
    private static Dictionary<string, string> DefaultMenu()
    {
        var menu = new Dictionary<string, string>();
        foreach (var item in DeepSettingsCatalog.Items)
        {
            menu[$"{item.P1:00}{item.P2:00}{item.P3:00}"] = "0";
        }
        for (var slot = 1; slot <= 5; slot++)
        {
            menu[$"0202{5 + slot:00}"] = "0";
        }
        return menu;
    }
}
