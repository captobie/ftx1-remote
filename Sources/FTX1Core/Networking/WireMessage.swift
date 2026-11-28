import Foundation

/// Commands a client (iOS/iPadOS, or the Mac's own local UI) can send
/// to the Mac hub over the WebSocket connection.
///
/// Kept as an enum with associated values internally, but encodes/decodes
/// to the flat `{"cmd": ..., "value": ...}` shape from the protocol draft
/// so it stays simple to read on the wire and easy to extend later.
public enum RigCommand: Sendable, Equatable {
    case setFrequency(hz: Int)
    /// Writes VFO B's frequency — whichever of Main/Sub isn't currently
    /// active (see `RigState.secondaryFrequencyHz`). Maps to
    /// `RigctldClient.setSecondaryFrequency(_:)`, the set-side counterpart
    /// of `getSecondaryFrequency()`.
    case setSecondaryFrequency(hz: Int)
    /// Switches which of Main/Sub is the active VFO — momentary, like
    /// `.triggerZeroIn`, no associated value. Maps to
    /// `RigctldClient.swapActiveVFO()`.
    case swapActiveVFO
    case setMode(RigMode)
    /// SUB's mode, by side — raw "MD1<code>" (`RigMode.catModeCode`), so
    /// unlike `.setMode` ("M currVFO") it doesn't depend on which side is
    /// active. Counterpart of `.setSecondaryFrequency`.
    case setSecondaryMode(RigMode)
    case setPTT(Bool)
    case setBand(String)
    /// 0.0–1.0, relative RFPOWER setting (not watts) — see `RigState.powerLevel`.
    case setPowerLevel(Double)
    /// CW break-in on/off — see `RigState.breakIn`. Maps to the FTX-1's own
    /// raw "BI" CAT command in `CommandQueue` (per the CAT Operation
    /// Reference Manual), not a hamlib func — doesn't distinguish semi vs.
    /// full break-in, which is a separate menu item on the real rig.
    case setBreakIn(Bool)
    /// CW electronic keyer on/off — see `RigState.keyerEnabled`. Maps to
    /// the FTX-1's raw "KR" CAT command.
    case setKeyer(Bool)
    /// CW keyer speed, 4-60 WPM — see `RigState.cwSpeedWpm`. Maps to the
    /// FTX-1's raw "KS" CAT command.
    case setCWSpeed(wpm: Int)
    /// CW sidetone/pitch, 300-1050 Hz in 10Hz steps — see
    /// `RigState.cwPitchHz`. Maps to the FTX-1's raw "KP" CAT command.
    case setCWPitch(hz: Int)
    /// CW (semi) break-in delay in milliseconds — must be one of
    /// `RigDelayCode.allValuesMs`. See `RigState.bkDelayMs`. Maps to the
    /// FTX-1's raw "SD" CAT command.
    case setBreakInDelay(ms: Int)
    /// CW spot on/off — see `RigState.cwSpot`. Maps to the FTX-1's raw "CS"
    /// CAT command.
    case setCWSpot(Bool)
    /// Triggers the FTX-1's CW auto zero-in function on the Main VFO —
    /// momentary, not a stored setting, so unlike every other case there's
    /// no associated value to round-trip. Maps to the FTX-1's raw "ZI0"
    /// CAT command (per the CAT Operation Reference Manual, "ZI" takes a
    /// Main/Sub selector rather than an on/off state, and documents no
    /// reply).
    case triggerZeroIn
    /// Monitor (sidetone) level, 0-100 — see `RigState.moniLevel`. Maps to
    /// the FTX-1's raw "ML" CAT command with its P1 sub-selector set to 1
    /// (level, as opposed to P1=0 for on/off, which this app doesn't
    /// expose).
    case setMoniLevel(level: Int)
    /// Selects which CW MESSAGE memory channel (1-5) is "active" on the
    /// rig — doesn't itself start playback or recording. Maps to the
    /// FTX-1's raw "LM" CAT command with P1=0 (the message-select
    /// sub-mode, as opposed to P1=1 for `setCWMessageRecording`).
    case selectCWMessageChannel(Int)
    /// Starts/stops recording spoken CW audio into whichever channel
    /// `selectCWMessageChannel` last selected. Maps to the FTX-1's raw
    /// "LM" CAT command with P1=1 (the record sub-mode).
    case setCWMessageRecording(Bool)
    /// Starts playback of a CW MESSAGE channel (0 to stop, 1-5 to play
    /// that channel) — independent of whatever `selectCWMessageChannel`
    /// last selected. Maps to the FTX-1's raw "KY" CAT command with P1
    /// fixed to 1 (CW MESSAGE Memory, as opposed to 0 for CW TEXT Memory
    /// / typed keyer-memory content, which this app doesn't expose).
    case playCWMessage(channel: Int)
    /// Starts playback of CW TEXT keyer memory `slot` (1-5), or stops any
    /// keyer-memory playback with 0. Maps to the FTX-1's raw "KY" with P1
    /// = 0 (CW TEXT Memory). The CW window's send pane writes the slot
    /// first (`RigctldClient.writeKeyerMemory`). Transmits only with
    /// break-in on (rig-confirmed 2026-10-02), and a second play while one
    /// runs restarts the message.
    case playCWTextMemory(slot: Int)
    /// MOX (manual transmit) on/off — see `RigState.moxEnabled`. Maps to the
    /// FTX-1's raw "MX" CAT command. Note this actually keys the
    /// transmitter, same as `setPTT`.
    case setMox(Bool)
    /// RF attenuator on/off — see `RigState.attEnabled`. Maps to the FTX-1's
    /// raw "RA" CAT command (P1 fixed to "0" per the manual).
    case setAtt(Bool)
    /// HF/50MHz preamp/IPO selector, 0-2 (IPO/AMP1/AMP2) — see
    /// `RigState.preampMode`. Maps to the FTX-1's raw "PA" CAT command with
    /// its band-selector P1 fixed to 0 (HF/50).
    case setPreamp(mode: Int)
    /// Antenna tuner engaged on/off — see `RigState.tunerEnabled`. Maps to
    /// the FTX-1's raw "AC" CAT command with P1/P2 fixed to 0/0 (internal
    /// tuner, Antenna-Tuner mode).
    case setTuner(Bool)
    /// Starts an antenna tuning cycle — momentary, not a stored setting
    /// (like `triggerZeroIn`, no associated value). Maps to the FTX-1's raw
    /// "AC" command with P3=3 ("Tuning Start"), same P1/P2 addressing as
    /// `setTuner` (P1=1 confirmed against this rig's real hardware, P2=0
    /// Antenna-Tuner mode).
    case triggerAntennaTune
    /// TFT display contrast, 0-20 — see `RigState.displayContrast`. Maps to
    /// the FTX-1's raw "DA" CAT command's P2 field (read-modify-write, since
    /// "DA" sets contrast/brightness/LED-brightness together — see
    /// `RigctldClient.setDisplaySettings(...)`).
    case setDisplayContrast(Int)
    /// TFT display backlight brightness ("dimmer"), 0-20 — see
    /// `RigState.displayDimmer`. Maps to the FTX-1's raw "DA" CAT command's
    /// P3 field, same read-modify-write mechanism as `setDisplayContrast`.
    case setDisplayDimmer(Int)
    /// Spectrum scope display level, -30.0 to +30.0 dB in 0.5dB steps — see
    /// `RigState.displayLevel`. Maps to the FTX-1's raw "SS" CAT command's
    /// LEVEL sub-function (P2=4).
    case setDisplayLevel(Double)
    /// Spectrum scope peak-hold level, 0-4 (LV1-LV5) — see
    /// `RigState.displayPeak`. Maps to "SS"'s PEAK sub-function (P2=1).
    case setDisplayPeak(Int)
    /// Spectrum scope marker on/off — see `RigState.displayMarker`. Maps to
    /// "SS"'s MARKER sub-function (P2=2).
    case setDisplayMarker(Bool)
    /// Spectrum scope color scheme, 0-10 (COLOR-1…COLOR-11) — see
    /// `RigState.displayColor`. Maps to "SS"'s COLOR sub-function (P2=3).
    case setDisplayColor(Int)
    /// Microphone gain, 0-100 — see `RigState.micGain`. Maps to the FTX-1's
    /// raw "MG" CAT command.
    case setMicGain(Int)
    /// AMC (Automatic Mic Compressor) output level, 1-100 — see
    /// `RigState.amcLevel`. Maps to the FTX-1's raw "AO" CAT command.
    case setAMCLevel(Int)
    /// VOX (voice-operated TX) on/off — see `RigState.voxEnabled`. Maps to
    /// the FTX-1's raw "VX" CAT command.
    case setVox(Bool)
    /// VOX gain, 0-100 — see `RigState.voxGain`. Maps to the FTX-1's raw
    /// "VG" CAT command.
    case setVoxGain(Int)
    /// VOX delay in milliseconds — must be one of `RigDelayCode.
    /// allValuesMs`, same non-linear 00-33 code as `setBreakInDelay`. See
    /// `RigState.voxDelayMs`. Maps to the FTX-1's raw "VD" CAT command.
    case setVoxDelay(ms: Int)
    /// Auto notch (DNF, "Digital Notch Filter" on the rig's own button
    /// label) on/off — see `RigState.dnfEnabled`. Maps to the FTX-1's raw
    /// "BC" CAT command, P1 fixed to "0" (MAIN-side), same fixed-sub-
    /// selector shape as "RA0"/"ML1".
    case setDNF(Bool)
    /// AGC mode, 0-4 (OFF/FAST/MID/SLOW/AUTO) — see `RigState.agcMode`.
    /// Maps to the FTX-1's raw "GT" CAT command, P1 fixed to "0"
    /// (MAIN-side). Only 0-4 are valid to *set*; the Read side can answer
    /// with 5/6 too (AUTO-MID/AUTO-SLOW, sub-states of AUTO) — see
    /// `RigctldClient`'s "GT0" read and `RigState.agcMode`'s doc comment.
    case setAGC(mode: Int)
    /// Parametric Microphone Equalizer on/off — see `RigState.micEQEnabled`.
    /// Maps to the FTX-1's raw "PR" (SPEECH PROCESSOR) CAT command, P1 fixed
    /// to "1" (Parametric Microphone Equalizer, as opposed to P1=0, the
    /// separate Speech Processor master on/off this app doesn't expose).
    /// The manual documents its own P2 as 1: OFF, 2: ON, but that's
    /// confirmed simply wrong against real hardware — see
    /// `RigState.micEQEnabled`'s doc comment. Real P2 is plain 0/1, so this
    /// is a normal `setRawBool`/`getRawBool` case in `CommandQueue`/
    /// `HubService`, no special encoding needed after all.
    case setMicEQ(Bool)
    /// Speech processor (compressor) level, 0-100 — see `RigState.
    /// procLevel`. 0 reads/sets as "OFF" per the manual, same convention as
    /// `RigState.moniLevel`. Maps to the FTX-1's raw "PL" (SPEECH PROCESSOR
    /// LEVEL) CAT command.
    case setProcLevel(Int)
    /// Noise blanker level, 0-10 — see `RigState.nbLevel`. 0 reads/sets as
    /// "OFF" per the manual, same convention as `setProcLevel`. Maps to the
    /// FTX-1's raw "NL" (NOISE BLANKER LEVEL) CAT command, P1 fixed to "0"
    /// (MAIN-side).
    case setNBLevel(Int)
    /// Digital noise reduction (DNR) level, 0-10 — see `RigState.dnrLevel`.
    /// Maps to the FTX-1's raw "RL" (NOISE REDUCTION LEVEL) CAT command, P1
    /// fixed to "0" (MAIN-side), same shape as `setNBLevel`.
    case setDNRLevel(Int)
    /// Filter width, as a raw 0-23 index — see `RigState.filterWidthIndex`.
    /// Maps to the FTX-1's raw "SH" (WIDTH) CAT command, P1 fixed to "0"
    /// (MAIN-side), P2 fixed to "0".
    case setFilterWidth(Int)
    /// IF SHIFT in Hz, -1200...1200 in 20 Hz steps — see
    /// `RigState.ifShiftHz`/`IFShift`. Maps to the FTX-1's raw "IS" CAT
    /// command via `RigctldClient.setIFShiftHz` (P1 fixed to "0"
    /// MAIN-side, P2 fixed to "0", signed 4-digit value). `CommandQueue`
    /// snaps the value with `IFShift.snapped` before sending.
    case setIFShift(hz: Int)
    /// Manual IF NOTCH on/off — see `RigState.notchEnabled`. Maps to the
    /// FTX-1's raw "BP" CAT command's P2=0 sub-function ("BP00" prefix,
    /// MAIN-side), whose value is a 3-digit 000/001 field.
    case setNotch(Bool)
    /// Manual IF NOTCH frequency in Hz, 10-3200 in 10 Hz steps — see
    /// `RigState.notchHz`/`IFNotch`. Maps to "BP"'s P2=1 sub-function
    /// ("BP01" prefix); `CommandQueue` snaps the value and converts it to
    /// the 3-digit 10 Hz-unit code the wire carries.
    case setNotchFrequency(hz: Int)
    /// CONTOUR on/off — see `RigState.contourEnabled`. Raw "CO" command,
    /// P2=0 sub-function ("CO00" prefix), 4-digit 0000/0001 field.
    case setContour(Bool)
    /// CONTOUR frequency in Hz, 10-3200 in 10 Hz steps — see
    /// `RigState.contourHz`/`IFContour`. "CO" P2=1 ("CO01"), 4-digit Hz.
    case setContourFrequency(hz: Int)
    /// APF (audio peak filter, CW only) on/off — see `RigState.apfEnabled`.
    /// "CO" P2=2 ("CO02"), 4-digit 0000/0001 field.
    case setAPF(Bool)
    /// APF offset from the CW pitch in Hz, −250…+250 in 10 Hz steps — see
    /// `RigState.apfHz`/`IFContour`. "CO" P2=3 ("CO03"); `CommandQueue`
    /// snaps the value and converts it to the 4-digit 0000-0050 code.
    case setAPFOffset(hz: Int)
    /// NARROW ("N/W") on/off — see `RigState.narrowEnabled`. Raw "NA" CAT
    /// command, P1 fixed to "0" (MAIN-side), plain boolean like `setDNF`.
    case setNarrow(Bool)
    /// Which receiver the filter commands above (`setFilterWidth`,
    /// `setIFShift`, `setNotch*`, `setContour*`, `setAPF*`, `setNarrow`)
    /// address — see `RigState.filterSide`/`FilterSide`. Those commands are
    /// unchanged and apply to the selected side, so they stay
    /// wire-compatible; `CommandQueue` holds the side and applies commands
    /// in FIFO order, so a switch followed immediately by a control change
    /// can't race. Wire value is the side's raw Int (0 MAIN, 1 SUB).
    case setFilterSide(FilterSide)
    /// HF antenna connector selector: 0 = ANT1, 1 = ANT2 — see
    /// `RigState.antSelect`. No dedicated mnemonic; goes through the same
    /// "EX" (MENU) passthrough as `.setMenuItem` below, addressed at Table
    /// 3's fixed p1=3/p2=7/p3=4 ("HF ANT SELECT").
    case setAntSelect(Int)
    /// TXW on/off — see `RigState.txwEnabled`. Maps to the FTX-1's raw "TS"
    /// CAT command, a bare boolean with no MAIN/SUB P1 selector.
    case setTXW(Bool)
    /// Selects which side transmits — see `RigState.txSide`. Maps to the
    /// FTX-1's raw "FT" (FUNCTION TX) CAT command. Wire value is the side's
    /// raw Int (0 MAIN, 1 SUB).
    case setTXSide(FilterSide)
    /// SPLIT on/off — see `RigState.splitEnabled`. Maps to the FTX-1's raw
    /// "ST" CAT command, a bare boolean with no MAIN/SUB P1 selector, like
    /// "TS". Split receives on MAIN and transmits on a second VFO ("FB").
    case setSplit(Bool)
    /// One side's clarifier offset in Hz — see `RigState.mainClarifier`/
    /// `Clarifier`. Raw "CF<s>01±dddd"; `CommandQueue` clamps it to
    /// `Clarifier.offsetRange`. The side is explicit (not the filter side
    /// `CommandQueue` holds), so a command can't land on the other side.
    case setClarifierOffset(side: FilterSide, hz: Int)
    /// One side's RX clarifier on/off. "CF" sets RX and TX in one write,
    /// so `CommandQueue` reads that side's TX enable from the rig first and
    /// writes it back unchanged.
    case setClarifierRX(side: FilterSide, on: Bool)
    /// One side's TX clarifier on/off — same read-then-write as
    /// `setClarifierRX`, keeping RX. Turning it on can move the transmit
    /// frequency, so the hubs refuse it (and offset changes) while keyed.
    case setClarifierTX(side: FilterSide, on: Bool)
    /// Squelch type, 0-5 (OFF/ENC/TSQ/DCS/PR FREQ/REV TONE) — see
    /// `RigState.squelchType`. Maps to the FTX-1's raw "CT" CAT command, P1
    /// fixed to "0" (MAIN-side).
    case setSquelchType(Int)
    /// Index into `RigCTCSSTone.allValuesHz` (0-49) — see
    /// `RigState.ctcssToneIndex`. Maps to the FTX-1's raw "CN" CAT command's
    /// P2=0 (CTCSS) sub-function, P1 fixed to "0" (MAIN-side).
    case setToneFreq(index: Int)
    /// Index into `RigDCSCode.allValues` (0-103) — see
    /// `RigState.dcsCodeIndex`. Maps to the FTX-1's raw "CN" CAT command's
    /// P2=1 (DCS) sub-function, same shape as `setToneFreq`.
    case setDCSCode(index: Int)
    /// Repeater shift direction, 0-3 (Simplex/Plus Shift/Minus Shift/ARS) —
    /// see `RigState.repeaterShiftMode`. Maps to the FTX-1's raw "OS"
    /// (OFFSET/REPEATER SHIFT) CAT command, P1 fixed to "0" (MAIN-side).
    case setRepeaterShift(mode: Int)
    /// APRS beacon type, 0-2 (OFF/AUTO/SMART) — see `RigState.aprsBeaconType`.
    /// No dedicated mnemonic; goes through the same "EX" (MENU) passthrough
    /// as `.setAntSelect`, addressed at Table 3's fixed p1=7/p2=1/p3=1
    /// ("BEACON TYPE").
    case setAPRSBeaconType(Int)
    /// FM channel step, 0-5 (5/6.25/10/12.5/20/25 kHz) — see
    /// `RigState.fmChannelStep`. No dedicated mnemonic; goes through the
    /// same "EX" (MENU) passthrough as `.setAPRSBeaconType`, addressed at
    /// Table 3's fixed p1=3/p2=6/p3=6 ("FM CH STEP").
    case setFMChannelStep(Int)
    /// Writes one item of the FTX-1's deep SET-mode settings (Radio/CW/
    /// Operation/Display/Extension/APRS Setting — see
    /// `DeepSettingsCatalog`), addressed by `p1`/`p2`/`p3` (category/tab/
    /// item) rather than a dedicated mnemonic. `rawValue` is already
    /// encoded to the item's expected CAT shape via
    /// `DeepSettingItem.encode(_:)` — this case is a generic passthrough,
    /// covering every item in the catalog with a single `RigCommand` case
    /// rather than one per item (there are ~300).
    case setMenuItem(p1: Int, p2: Int, p3: Int, rawValue: String)
    /// Sets VFO A's VFO-vs-memory mode explicitly (not a toggle — see
    /// `RigState.vfoMemoryMode`'s doc comment for why an explicit target
    /// state is preferred over a blind toggle command). Maps to the FTX-1's
    /// raw "VM" CAT command, P1 fixed to MAIN-side.
    case setVFOMemoryMode(memory: Bool)
    /// SUB's VFO-vs-memory mode, the same as `.setVFOMemoryMode` with the
    /// "VM" P1 = SUB. Its own command, not a side field on the MAIN one,
    /// so an older hub just ignores it instead of switching MAIN.
    case setSubVFOMemoryMode(memory: Bool)
    /// Directly selects a MAIN-side memory channel (`RigState.memoryChannelRange`) — see
    /// `RigState.memoryChannel`. Maps to the FTX-1's raw "MC" CAT command,
    /// P1 fixed to MAIN-side.
    case setMemoryChannel(Int)
    /// Steps the MAIN-side memory channel up/down by one — see
    /// `RigctldClient.stepMemoryChannel(up:)` for why this stays a distinct
    /// command rather than the client resolving it to `setMemoryChannel`
    /// itself (the true current channel and wrap behavior are server-side
    /// concerns, not something the client should assume). Maps to the
    /// FTX-1's raw "CH" CAT command.
    case stepMemoryChannel(up: Bool)
    /// SUB-side counterpart of `setMemoryChannel` — see
    /// `RigState.subMemoryChannel`. Maps to the FTX-1's raw "MC" CAT
    /// command with P1 = 1 (SUB-side).
    case setSubMemoryChannel(Int)
    /// SUB-side counterpart of `stepMemoryChannel`. "CH" has no MAIN/SUB
    /// selector, so this steps "MC1" instead, skipping blank channels —
    /// see `CommandQueue`.
    case stepSubMemoryChannel(up: Bool)
    /// Recalls a memory channel on one side, entering Memory mode on that
    /// side if it's in VFO mode — the memory list window's MAIN/SUB
    /// buttons. "MC<side>" then "VM<side>11" (see `CommandQueue`).
    case recallMemoryChannel(channel: Int, sub: Bool)
    /// Starts (up/down) or stops the rig's own scan on one side — raw
    /// "SC<side><n>". The hub only starts it while that side is in Memory
    /// mode, so it's a memory scan; sending up/down again while paused
    /// resumes past the busy channel (rig-confirmed 2026-10-06), which is
    /// how Skip works. A stop with either side's P1 stops both sides' scans.
    case setMemoryScan(MemoryScanDirection, side: FilterSide)
    /// Asks the hub to re-read its memory channel list from the rig
    /// (`MemoryListStore.refresh()`); the result comes back as
    /// `MemoryListPush`es. Never reaches the rig as such — `CommandQueue`
    /// ignores it.
    case refreshMemoryList
    /// The hub's manual audio-channel override (the Mac's speaker button
    /// next to swap), from a client: sets `HubService.audioChannelsSwapped`,
    /// echoed back as `RigState.audioChannelsSwapped`. Never reaches the
    /// rig — `CommandQueue` ignores it.
    case setAudioChannelsSwapped(Bool)
    /// The hub's Enable Transmit (the Mac's Settings → rigctld toggle),
    /// from a client — the iPad hub screen's lock button (user decision
    /// 2026-10-14: the iPad can both lock and unlock). Sets `HubService.
    /// transmitEnabled`, echoed back as `RigState.transmitEnabled`. Never
    /// reaches the rig — `CommandQueue` ignores it. A hub that predates it
    /// can't decode it and ignores it.
    case setTransmitEnabled(Bool)

    /// The three clarifier commands.
    public var isClarifierCommand: Bool {
        switch self {
        case .setClarifierOffset, .setClarifierRX, .setClarifierTX: return true
        default: return false
        }
    }

    /// RX CLAR on/off — the one clarifier command that can't move the
    /// transmit frequency.
    public var isClarifierRXOnly: Bool {
        if case .setClarifierRX = self { return true }
        return false
    }

    /// Wire payload for `.setClarifierOffset`.
    private struct ClarifierOffsetPayload: Codable, Sendable, Equatable {
        let side: FilterSide
        let hz: Int
    }

    /// Wire payload for `.setClarifierRX`/`.setClarifierTX`.
    private struct ClarifierEnablePayload: Codable, Sendable, Equatable {
        let side: FilterSide
        let on: Bool
    }

    /// Wire payload for `.setMemoryScan`.
    private struct MemoryScanPayload: Codable, Sendable, Equatable {
        let direction: MemoryScanDirection
        let side: FilterSide
    }

    /// Wire payload for `.recallMemoryChannel`.
    private struct RecallMemoryPayload: Codable, Sendable, Equatable {
        let channel: Int
        let sub: Bool
    }

    /// Wire payload for `.setMenuItem`, the one case here with more than a
    /// single associated value.
    private struct MenuItemPayload: Codable, Sendable, Equatable {
        let p1: Int
        let p2: Int
        let p3: Int
        let rawValue: String
    }

    private enum CodingKeys: String, CodingKey {
        case cmd
        case value
    }

    // Internal (not private) so HubWireFixtureTests can check that
    // Tests/WireFixtures/rig-commands.json covers every command.
    enum CommandName: String, Codable, CaseIterable {
        case setFreq = "set_freq"
        case setSecondaryFreq = "set_secondary_freq"
        case swapActiveVFO = "swap_active_vfo"
        case setMode = "set_mode"
        case setSecondaryMode = "set_secondary_mode"
        case ptt
        case setBand = "set_band"
        case setPower = "set_power"
        case setBreakIn = "set_break_in"
        case setKeyer = "set_keyer"
        case setCWSpeed = "set_cw_speed"
        case setCWPitch = "set_cw_pitch"
        case setBreakInDelay = "set_bk_delay"
        case setCWSpot = "set_cw_spot"
        case triggerZeroIn = "zero_in"
        case setMoniLevel = "set_moni_level"
        case selectCWMessageChannel = "select_cw_message_channel"
        case setCWMessageRecording = "set_cw_message_recording"
        case playCWMessage = "play_cw_message"
        case playCWTextMemory = "play_cw_text_memory"
        case setMox = "set_mox"
        case setAtt = "set_att"
        case setPreamp = "set_preamp"
        case setTuner = "set_tuner"
        case triggerAntennaTune = "trigger_antenna_tune"
        case setDisplayContrast = "set_display_contrast"
        case setDisplayDimmer = "set_display_dimmer"
        case setDisplayLevel = "set_display_level"
        case setDisplayPeak = "set_display_peak"
        case setDisplayMarker = "set_display_marker"
        case setDisplayColor = "set_display_color"
        case setMicGain = "set_mic_gain"
        case setAMCLevel = "set_amc_level"
        case setVox = "set_vox"
        case setVoxGain = "set_vox_gain"
        case setVoxDelay = "set_vox_delay"
        case setDNF = "set_dnf"
        case setAGC = "set_agc"
        case setMicEQ = "set_mic_eq"
        case setProcLevel = "set_proc_level"
        case setNBLevel = "set_nb_level"
        case setDNRLevel = "set_dnr_level"
        case setFilterWidth = "set_filter_width"
        case setIFShift = "set_if_shift"
        case setNotch = "set_notch"
        case setNotchFrequency = "set_notch_freq"
        case setContour = "set_contour"
        case setContourFrequency = "set_contour_freq"
        case setAPF = "set_apf"
        case setAPFOffset = "set_apf_offset"
        case setNarrow = "set_narrow"
        case setFilterSide = "set_filter_side"
        case setAntSelect = "set_ant_select"
        case setTXW = "set_txw"
        case setTXSide = "set_tx_side"
        case setSplit = "set_split"
        case setClarifierOffset = "set_clarifier_offset"
        case setClarifierRX = "set_clarifier_rx"
        case setClarifierTX = "set_clarifier_tx"
        case setSquelchType = "set_squelch_type"
        case setToneFreq = "set_tone_freq"
        case setDCSCode = "set_dcs_code"
        case setRepeaterShift = "set_repeater_shift"
        case setAPRSBeaconType = "set_aprs_beacon_type"
        case setFMChannelStep = "set_fm_channel_step"
        case setMenuItem = "set_menu_item"
        case setVFOMemoryMode = "set_vfo_memory_mode"
        case setSubVFOMemoryMode = "set_sub_vfo_memory_mode"
        case setMemoryChannel = "set_memory_channel"
        case stepMemoryChannel = "step_memory_channel"
        case setSubMemoryChannel = "set_sub_memory_channel"
        case stepSubMemoryChannel = "step_sub_memory_channel"
        case recallMemoryChannel = "recall_memory_channel"
        case setMemoryScan = "set_memory_scan"
        case refreshMemoryList = "refresh_memory_list"
        case setAudioChannelsSwapped = "set_audio_channels_swapped"
        case setTransmitEnabled = "set_transmit_enabled"
    }
}

extension RigCommand: Codable {
    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        let name = try container.decode(CommandName.self, forKey: .cmd)
        switch name {
        case .setFreq:
            self = .setFrequency(hz: try container.decode(Int.self, forKey: .value))
        case .setSecondaryFreq:
            self = .setSecondaryFrequency(hz: try container.decode(Int.self, forKey: .value))
        case .swapActiveVFO:
            self = .swapActiveVFO
        case .setMode:
            self = .setMode(try container.decode(RigMode.self, forKey: .value))
        case .setSecondaryMode:
            self = .setSecondaryMode(try container.decode(RigMode.self, forKey: .value))
        case .refreshMemoryList:
            self = .refreshMemoryList
        case .setAudioChannelsSwapped:
            self = .setAudioChannelsSwapped(try container.decode(Bool.self, forKey: .value))
        case .setTransmitEnabled:
            self = .setTransmitEnabled(try container.decode(Bool.self, forKey: .value))
        case .ptt:
            self = .setPTT(try container.decode(Bool.self, forKey: .value))
        case .setBand:
            self = .setBand(try container.decode(String.self, forKey: .value))
        case .setPower:
            self = .setPowerLevel(try container.decode(Double.self, forKey: .value))
        case .setBreakIn:
            self = .setBreakIn(try container.decode(Bool.self, forKey: .value))
        case .setKeyer:
            self = .setKeyer(try container.decode(Bool.self, forKey: .value))
        case .setCWSpeed:
            self = .setCWSpeed(wpm: try container.decode(Int.self, forKey: .value))
        case .setCWPitch:
            self = .setCWPitch(hz: try container.decode(Int.self, forKey: .value))
        case .setBreakInDelay:
            self = .setBreakInDelay(ms: try container.decode(Int.self, forKey: .value))
        case .setCWSpot:
            self = .setCWSpot(try container.decode(Bool.self, forKey: .value))
        case .triggerZeroIn:
            self = .triggerZeroIn
        case .setMoniLevel:
            self = .setMoniLevel(level: try container.decode(Int.self, forKey: .value))
        case .selectCWMessageChannel:
            self = .selectCWMessageChannel(try container.decode(Int.self, forKey: .value))
        case .setCWMessageRecording:
            self = .setCWMessageRecording(try container.decode(Bool.self, forKey: .value))
        case .playCWMessage:
            self = .playCWMessage(channel: try container.decode(Int.self, forKey: .value))
        case .playCWTextMemory:
            self = .playCWTextMemory(slot: try container.decode(Int.self, forKey: .value))
        case .setMox:
            self = .setMox(try container.decode(Bool.self, forKey: .value))
        case .setAtt:
            self = .setAtt(try container.decode(Bool.self, forKey: .value))
        case .setPreamp:
            self = .setPreamp(mode: try container.decode(Int.self, forKey: .value))
        case .setTuner:
            self = .setTuner(try container.decode(Bool.self, forKey: .value))
        case .triggerAntennaTune:
            self = .triggerAntennaTune
        case .setDisplayContrast:
            self = .setDisplayContrast(try container.decode(Int.self, forKey: .value))
        case .setDisplayDimmer:
            self = .setDisplayDimmer(try container.decode(Int.self, forKey: .value))
        case .setDisplayLevel:
            self = .setDisplayLevel(try container.decode(Double.self, forKey: .value))
        case .setDisplayPeak:
            self = .setDisplayPeak(try container.decode(Int.self, forKey: .value))
        case .setDisplayMarker:
            self = .setDisplayMarker(try container.decode(Bool.self, forKey: .value))
        case .setDisplayColor:
            self = .setDisplayColor(try container.decode(Int.self, forKey: .value))
        case .setMicGain:
            self = .setMicGain(try container.decode(Int.self, forKey: .value))
        case .setAMCLevel:
            self = .setAMCLevel(try container.decode(Int.self, forKey: .value))
        case .setVox:
            self = .setVox(try container.decode(Bool.self, forKey: .value))
        case .setVoxGain:
            self = .setVoxGain(try container.decode(Int.self, forKey: .value))
        case .setVoxDelay:
            self = .setVoxDelay(ms: try container.decode(Int.self, forKey: .value))
        case .setDNF:
            self = .setDNF(try container.decode(Bool.self, forKey: .value))
        case .setAGC:
            self = .setAGC(mode: try container.decode(Int.self, forKey: .value))
        case .setMicEQ:
            self = .setMicEQ(try container.decode(Bool.self, forKey: .value))
        case .setProcLevel:
            self = .setProcLevel(try container.decode(Int.self, forKey: .value))
        case .setNBLevel:
            self = .setNBLevel(try container.decode(Int.self, forKey: .value))
        case .setDNRLevel:
            self = .setDNRLevel(try container.decode(Int.self, forKey: .value))
        case .setFilterWidth:
            self = .setFilterWidth(try container.decode(Int.self, forKey: .value))
        case .setIFShift:
            self = .setIFShift(hz: try container.decode(Int.self, forKey: .value))
        case .setNotch:
            self = .setNotch(try container.decode(Bool.self, forKey: .value))
        case .setNotchFrequency:
            self = .setNotchFrequency(hz: try container.decode(Int.self, forKey: .value))
        case .setContour:
            self = .setContour(try container.decode(Bool.self, forKey: .value))
        case .setContourFrequency:
            self = .setContourFrequency(hz: try container.decode(Int.self, forKey: .value))
        case .setAPF:
            self = .setAPF(try container.decode(Bool.self, forKey: .value))
        case .setAPFOffset:
            self = .setAPFOffset(hz: try container.decode(Int.self, forKey: .value))
        case .setNarrow:
            self = .setNarrow(try container.decode(Bool.self, forKey: .value))
        case .setFilterSide:
            self = .setFilterSide(try container.decode(FilterSide.self, forKey: .value))
        case .setAntSelect:
            self = .setAntSelect(try container.decode(Int.self, forKey: .value))
        case .setTXW:
            self = .setTXW(try container.decode(Bool.self, forKey: .value))
        case .setTXSide:
            self = .setTXSide(try container.decode(FilterSide.self, forKey: .value))
        case .setSplit:
            self = .setSplit(try container.decode(Bool.self, forKey: .value))
        case .setClarifierOffset:
            let payload = try container.decode(ClarifierOffsetPayload.self, forKey: .value)
            self = .setClarifierOffset(side: payload.side, hz: payload.hz)
        case .setClarifierRX:
            let payload = try container.decode(ClarifierEnablePayload.self, forKey: .value)
            self = .setClarifierRX(side: payload.side, on: payload.on)
        case .setClarifierTX:
            let payload = try container.decode(ClarifierEnablePayload.self, forKey: .value)
            self = .setClarifierTX(side: payload.side, on: payload.on)
        case .setSquelchType:
            self = .setSquelchType(try container.decode(Int.self, forKey: .value))
        case .setToneFreq:
            self = .setToneFreq(index: try container.decode(Int.self, forKey: .value))
        case .setDCSCode:
            self = .setDCSCode(index: try container.decode(Int.self, forKey: .value))
        case .setRepeaterShift:
            self = .setRepeaterShift(mode: try container.decode(Int.self, forKey: .value))
        case .setAPRSBeaconType:
            self = .setAPRSBeaconType(try container.decode(Int.self, forKey: .value))
        case .setFMChannelStep:
            self = .setFMChannelStep(try container.decode(Int.self, forKey: .value))
        case .setMenuItem:
            let payload = try container.decode(MenuItemPayload.self, forKey: .value)
            self = .setMenuItem(p1: payload.p1, p2: payload.p2, p3: payload.p3, rawValue: payload.rawValue)
        case .setVFOMemoryMode:
            self = .setVFOMemoryMode(memory: try container.decode(Bool.self, forKey: .value))
        case .setSubVFOMemoryMode:
            self = .setSubVFOMemoryMode(memory: try container.decode(Bool.self, forKey: .value))
        case .setMemoryChannel:
            self = .setMemoryChannel(try container.decode(Int.self, forKey: .value))
        case .stepMemoryChannel:
            self = .stepMemoryChannel(up: try container.decode(Bool.self, forKey: .value))
        case .setSubMemoryChannel:
            self = .setSubMemoryChannel(try container.decode(Int.self, forKey: .value))
        case .stepSubMemoryChannel:
            self = .stepSubMemoryChannel(up: try container.decode(Bool.self, forKey: .value))
        case .recallMemoryChannel:
            let payload = try container.decode(RecallMemoryPayload.self, forKey: .value)
            self = .recallMemoryChannel(channel: payload.channel, sub: payload.sub)
        case .setMemoryScan:
            let payload = try container.decode(MemoryScanPayload.self, forKey: .value)
            self = .setMemoryScan(payload.direction, side: payload.side)
        }
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: CodingKeys.self)
        switch self {
        case .setFrequency(let hz):
            try container.encode(CommandName.setFreq, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .setSecondaryFrequency(let hz):
            try container.encode(CommandName.setSecondaryFreq, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .swapActiveVFO:
            try container.encode(CommandName.swapActiveVFO, forKey: .cmd)
        case .setMode(let mode):
            try container.encode(CommandName.setMode, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setSecondaryMode(let mode):
            try container.encode(CommandName.setSecondaryMode, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .refreshMemoryList:
            try container.encode(CommandName.refreshMemoryList, forKey: .cmd)
        case .setAudioChannelsSwapped(let swapped):
            try container.encode(CommandName.setAudioChannelsSwapped, forKey: .cmd)
            try container.encode(swapped, forKey: .value)
        case .setTransmitEnabled(let enabled):
            try container.encode(CommandName.setTransmitEnabled, forKey: .cmd)
            try container.encode(enabled, forKey: .value)
        case .setPTT(let on):
            try container.encode(CommandName.ptt, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setBand(let band):
            try container.encode(CommandName.setBand, forKey: .cmd)
            try container.encode(band, forKey: .value)
        case .setPowerLevel(let level):
            try container.encode(CommandName.setPower, forKey: .cmd)
            try container.encode(level, forKey: .value)
        case .setBreakIn(let on):
            try container.encode(CommandName.setBreakIn, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setKeyer(let on):
            try container.encode(CommandName.setKeyer, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setCWSpeed(let wpm):
            try container.encode(CommandName.setCWSpeed, forKey: .cmd)
            try container.encode(wpm, forKey: .value)
        case .setCWPitch(let hz):
            try container.encode(CommandName.setCWPitch, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .setBreakInDelay(let ms):
            try container.encode(CommandName.setBreakInDelay, forKey: .cmd)
            try container.encode(ms, forKey: .value)
        case .setCWSpot(let on):
            try container.encode(CommandName.setCWSpot, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .triggerZeroIn:
            try container.encode(CommandName.triggerZeroIn, forKey: .cmd)
        case .setMoniLevel(let level):
            try container.encode(CommandName.setMoniLevel, forKey: .cmd)
            try container.encode(level, forKey: .value)
        case .selectCWMessageChannel(let channel):
            try container.encode(CommandName.selectCWMessageChannel, forKey: .cmd)
            try container.encode(channel, forKey: .value)
        case .setCWMessageRecording(let on):
            try container.encode(CommandName.setCWMessageRecording, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .playCWMessage(let channel):
            try container.encode(CommandName.playCWMessage, forKey: .cmd)
            try container.encode(channel, forKey: .value)
        case .playCWTextMemory(let slot):
            try container.encode(CommandName.playCWTextMemory, forKey: .cmd)
            try container.encode(slot, forKey: .value)
        case .setMox(let on):
            try container.encode(CommandName.setMox, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setAtt(let on):
            try container.encode(CommandName.setAtt, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setPreamp(let mode):
            try container.encode(CommandName.setPreamp, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setTuner(let on):
            try container.encode(CommandName.setTuner, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .triggerAntennaTune:
            try container.encode(CommandName.triggerAntennaTune, forKey: .cmd)
        case .setDisplayContrast(let value):
            try container.encode(CommandName.setDisplayContrast, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setDisplayDimmer(let value):
            try container.encode(CommandName.setDisplayDimmer, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setDisplayLevel(let value):
            try container.encode(CommandName.setDisplayLevel, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setDisplayPeak(let value):
            try container.encode(CommandName.setDisplayPeak, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setDisplayMarker(let on):
            try container.encode(CommandName.setDisplayMarker, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setDisplayColor(let value):
            try container.encode(CommandName.setDisplayColor, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setMicGain(let value):
            try container.encode(CommandName.setMicGain, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setAMCLevel(let value):
            try container.encode(CommandName.setAMCLevel, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setVox(let on):
            try container.encode(CommandName.setVox, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setVoxGain(let value):
            try container.encode(CommandName.setVoxGain, forKey: .cmd)
            try container.encode(value, forKey: .value)
        case .setVoxDelay(let ms):
            try container.encode(CommandName.setVoxDelay, forKey: .cmd)
            try container.encode(ms, forKey: .value)
        case .setDNF(let on):
            try container.encode(CommandName.setDNF, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setAGC(let mode):
            try container.encode(CommandName.setAGC, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setMicEQ(let on):
            try container.encode(CommandName.setMicEQ, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setProcLevel(let level):
            try container.encode(CommandName.setProcLevel, forKey: .cmd)
            try container.encode(level, forKey: .value)
        case .setNBLevel(let level):
            try container.encode(CommandName.setNBLevel, forKey: .cmd)
            try container.encode(level, forKey: .value)
        case .setDNRLevel(let level):
            try container.encode(CommandName.setDNRLevel, forKey: .cmd)
            try container.encode(level, forKey: .value)
        case .setFilterWidth(let index):
            try container.encode(CommandName.setFilterWidth, forKey: .cmd)
            try container.encode(index, forKey: .value)
        case .setIFShift(let hz):
            try container.encode(CommandName.setIFShift, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .setNotch(let on):
            try container.encode(CommandName.setNotch, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setNotchFrequency(let hz):
            try container.encode(CommandName.setNotchFrequency, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .setContour(let on):
            try container.encode(CommandName.setContour, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setContourFrequency(let hz):
            try container.encode(CommandName.setContourFrequency, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .setAPF(let on):
            try container.encode(CommandName.setAPF, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setAPFOffset(let hz):
            try container.encode(CommandName.setAPFOffset, forKey: .cmd)
            try container.encode(hz, forKey: .value)
        case .setNarrow(let on):
            try container.encode(CommandName.setNarrow, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setFilterSide(let side):
            try container.encode(CommandName.setFilterSide, forKey: .cmd)
            try container.encode(side, forKey: .value)
        case .setAntSelect(let mode):
            try container.encode(CommandName.setAntSelect, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setTXSide(let side):
            try container.encode(CommandName.setTXSide, forKey: .cmd)
            try container.encode(side, forKey: .value)
        case .setSplit(let on):
            try container.encode(CommandName.setSplit, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setClarifierOffset(let side, let hz):
            try container.encode(CommandName.setClarifierOffset, forKey: .cmd)
            try container.encode(ClarifierOffsetPayload(side: side, hz: hz), forKey: .value)
        case .setClarifierRX(let side, let on):
            try container.encode(CommandName.setClarifierRX, forKey: .cmd)
            try container.encode(ClarifierEnablePayload(side: side, on: on), forKey: .value)
        case .setClarifierTX(let side, let on):
            try container.encode(CommandName.setClarifierTX, forKey: .cmd)
            try container.encode(ClarifierEnablePayload(side: side, on: on), forKey: .value)
        case .setTXW(let on):
            try container.encode(CommandName.setTXW, forKey: .cmd)
            try container.encode(on, forKey: .value)
        case .setSquelchType(let mode):
            try container.encode(CommandName.setSquelchType, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setToneFreq(let index):
            try container.encode(CommandName.setToneFreq, forKey: .cmd)
            try container.encode(index, forKey: .value)
        case .setDCSCode(let index):
            try container.encode(CommandName.setDCSCode, forKey: .cmd)
            try container.encode(index, forKey: .value)
        case .setRepeaterShift(let mode):
            try container.encode(CommandName.setRepeaterShift, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setAPRSBeaconType(let mode):
            try container.encode(CommandName.setAPRSBeaconType, forKey: .cmd)
            try container.encode(mode, forKey: .value)
        case .setFMChannelStep(let step):
            try container.encode(CommandName.setFMChannelStep, forKey: .cmd)
            try container.encode(step, forKey: .value)
        case .setMenuItem(let p1, let p2, let p3, let rawValue):
            try container.encode(CommandName.setMenuItem, forKey: .cmd)
            try container.encode(MenuItemPayload(p1: p1, p2: p2, p3: p3, rawValue: rawValue), forKey: .value)
        case .setVFOMemoryMode(let memory):
            try container.encode(CommandName.setVFOMemoryMode, forKey: .cmd)
            try container.encode(memory, forKey: .value)
        case .setSubVFOMemoryMode(let memory):
            try container.encode(CommandName.setSubVFOMemoryMode, forKey: .cmd)
            try container.encode(memory, forKey: .value)
        case .setMemoryChannel(let channel):
            try container.encode(CommandName.setMemoryChannel, forKey: .cmd)
            try container.encode(channel, forKey: .value)
        case .stepMemoryChannel(let up):
            try container.encode(CommandName.stepMemoryChannel, forKey: .cmd)
            try container.encode(up, forKey: .value)
        case .setSubMemoryChannel(let channel):
            try container.encode(CommandName.setSubMemoryChannel, forKey: .cmd)
            try container.encode(channel, forKey: .value)
        case .stepSubMemoryChannel(let up):
            try container.encode(CommandName.stepSubMemoryChannel, forKey: .cmd)
            try container.encode(up, forKey: .value)
        case .recallMemoryChannel(let channel, let sub):
            try container.encode(CommandName.recallMemoryChannel, forKey: .cmd)
            try container.encode(RecallMemoryPayload(channel: channel, sub: sub), forKey: .value)
        case .setMemoryScan(let direction, let side):
            try container.encode(CommandName.setMemoryScan, forKey: .cmd)
            try container.encode(MemoryScanPayload(direction: direction, side: side), forKey: .value)
        }
    }
}

/// Server -> client push. Sent by the Mac hub whenever rigctld reports
/// a change, or as a full snapshot right after a client connects.
public struct RigStatePush: Codable, Sendable, Equatable {
    public let type: String  // "state" — reserved for future push types (e.g. "log", "error")
    public let state: RigState

    public init(state: RigState) {
        self.type = "state"
        self.state = state
    }
}

/// Server -> client push of the hub's memory channel list (the Mac's
/// `MemoryListStore`), sent when it changes — at most once a second while
/// a scan runs — and to each client on connect. A client that predates it
/// fails to decode it as a `RigStatePush` and ignores it.
public struct MemoryListPush: Codable, Sendable, Equatable {
    public let type: String  // "memory_list"
    public let list: MemoryListSnapshot

    public init(list: MemoryListSnapshot) {
        self.type = "memory_list"
        self.list = list
    }
}

/// Server -> client push of the hub's decoded APRS history (the Mac's
/// `APRSStore`) for the iPad's S.LIST/M.LIST panes: the iPad can't decode
/// APRS itself on this route, since the relayed audio is 8 kHz (too few
/// samples per bit for `AFSKDemodulator`). The whole history each time
/// (bounded by the Mac's `APRSSettings.maxStations`/`maxMessages`), sent
/// when it changes — at most once every 2 s — and to each client on
/// connect. An older client fails to decode it and ignores it.
public struct APRSListPush: Codable, Sendable, Equatable {
    public let type: String  // "aprs_list"
    public let stations: [APRSStation]
    public let messages: [APRSMessage]

    public static let typeName = "aprs_list"

    public init(stations: [APRSStation], messages: [APRSMessage]) {
        self.type = Self.typeName
        self.stations = stations
        self.messages = messages
    }
}

/// Client -> server: read one Deep Settings item ("EX" `p1`/`p2`/`p3`, see
/// `DeepSettingsCatalog`) — what `DeepSettingsView` needs on the hub
/// route. Not a `RigCommand`: it never reaches the rig through
/// `CommandQueue`, and the answer (`MenuItemPush`) goes only to the client
/// that asked. A hub that predates it ignores it (it doesn't decode as a
/// `RigCommand`), so the client's read times out.
public struct MenuItemReadRequest: Codable, Sendable, Equatable {
    public let type: String  // "read_menu_item"
    public let p1: Int
    public let p2: Int
    public let p3: Int

    public static let typeName = "read_menu_item"

    public init(p1: Int, p2: Int, p3: Int) {
        self.type = Self.typeName
        self.p1 = p1
        self.p2 = p2
        self.p3 = p3
    }
}

/// Server -> client answer to a `MenuItemReadRequest`: the item's raw P4
/// value, nil if the hub couldn't read it.
public struct MenuItemPush: Codable, Sendable, Equatable {
    public let type: String  // "menu_item"
    public let p1: Int
    public let p2: Int
    public let p3: Int
    public let value: String?

    public static let typeName = "menu_item"

    public init(p1: Int, p2: Int, p3: Int, value: String?) {
        self.type = Self.typeName
        self.p1 = p1
        self.p2 = p2
        self.p3 = p3
        self.value = value
    }
}

/// Client -> server: the CW send section's keyer memory, on the hub route
/// (the iPad's `CWSender`, through `RigClientViewModel`). With `text`,
/// writes CW TEXT keyer memory `slot` (`RigctldClient.writeKeyerMemory`);
/// without, makes sure `slot` is a TEXT memory (`HubService.
/// ensureCWTextMemory`). Neither transmits — playing is the transmit-gated
/// `RigCommand.playCWTextMemory`. Like `MenuItemReadRequest`, not a
/// `RigCommand`: the answer (`CWKeyerReply`, same `id`) goes only to the
/// client that asked, and a hub that predates it never answers.
///
/// With an `action`, it's about the keyer lease instead (the hub's CW
/// keyer coordinator, `RigWebSocketServer`): `.acquire` asks for the keyer
/// (granted, or `CWKeyerReply.busy` names who has it), `.release` gives it
/// back. A write, check or play needs the lease.
public struct CWKeyerRequest: Codable, Sendable, Equatable {
    public enum Action: String, Codable, Sendable {
        case acquire
        case release
    }

    public let type: String  // "cw_keyer"
    public let id: Int
    public let slot: Int
    public let text: String?
    public let action: Action?

    public static let typeName = "cw_keyer"

    public init(id: Int, slot: Int, text: String?) {
        self.type = Self.typeName
        self.id = id
        self.slot = slot
        self.text = text
        self.action = nil
    }

    public init(id: Int, action: Action) {
        self.type = Self.typeName
        self.id = id
        self.slot = 0
        self.text = nil
        self.action = action
    }
}

/// Server -> client answer to a `CWKeyerRequest`: what the rig stored (a
/// write), or `error` if it failed. Both nil after a successful TEXT check
/// or a granted acquire. `busy` answers an acquire the hub couldn't grant:
/// who has the keyer, e.g. "the Mac's CW window".
///
/// `error` and `busy` are English text. Since localization, the Mac hub
/// also sends `errorCode`/`busyCode` (`ErrorCode`/`Holder` raw values) and
/// clients show their own text for a code they know; the English stays
/// for clients from before the codes, and is all the Windows hub sends.
/// The codes are plain strings on the wire, never decoded as enums, so a
/// code added later can't make an older client drop the reply.
public struct CWKeyerReply: Codable, Sendable, Equatable {
    public let type: String  // "cw_keyer_reply"
    public let id: Int
    public let stored: String?
    public let error: String?
    public let busy: String?
    public let errorCode: String?
    public let busyCode: String?

    public static let typeName = "cw_keyer_reply"

    public init(id: Int, stored: String?, error: String?, busy: String? = nil,
                errorCode: String? = nil, busyCode: String? = nil) {
        self.type = Self.typeName
        self.id = id
        self.stored = stored
        self.error = error
        self.busy = busy
        self.errorCode = errorCode
        self.busyCode = busyCode
    }

    /// Why the hub refused or failed a keyer request (`errorCode`).
    public enum ErrorCode: String, Sendable, CaseIterable {
        /// The request's slot isn't 1–5.
        case badSlot = "keyer_bad_slot"
        /// Over 50 characters, or one the keyer can't send.
        case badText = "keyer_bad_text"
        /// Another sender holds the keyer lease; `busyCode` says who.
        case notHolder = "keyer_not_holder"
        // The rig link failed: one per `RigctldError` case.
        case rigctldNotConnected = "rigctld_not_connected"
        case rigctldBadResponse = "rigctld_bad_response"
        case rigctldUnreachable = "rigctld_unreachable"
        case rigctldTimeout = "rigctld_timeout"
        case rigctldConnectionLost = "rigctld_connection_lost"
        case keyerRejected = "keyer_rejected"
    }

    /// Who holds the keyer lease (`busyCode`), as seen by the asker.
    public enum Holder: String, Sendable, CaseIterable {
        case macCWWindow = "mac_cw_window"
        /// A hub client, told to the Mac's own CW window.
        case hubDevice = "hub_device"
        /// A hub client other than the asking one.
        case otherHubDevice = "other_hub_device"

        /// The fixed English `busy` text, for clients without the codes.
        public var wireText: String {
            switch self {
            case .macCWWindow: "the Mac's CW window"
            case .hubDevice: "a device on the hub"
            case .otherHubDevice: "another device on the hub"
            }
        }
    }
}

/// Who has the keyer when an acquire isn't granted: a `Holder` code, or
/// just the hub's English `busy` text (an older or the Windows hub).
public enum CWKeyerBusy: Sendable, Equatable {
    case holder(CWKeyerReply.Holder)
    case text(String)

    /// Reads an acquire's reply: nil = granted.
    public init?(reply: CWKeyerReply) {
        if let code = reply.busyCode, let holder = CWKeyerReply.Holder(rawValue: code) {
            self = .holder(holder)
        } else if let text = reply.busy {
            self = .text(text)
        } else {
            return nil
        }
    }
}

extension RigctldError {
    /// This error as a `CWKeyerReply.ErrorCode`.
    public var keyerErrorCode: CWKeyerReply.ErrorCode {
        switch self {
        case .notConnected: .rigctldNotConnected
        case .badResponse: .rigctldBadResponse
        case .connectTimedOut, .connectionRefused, .hostNotFound: .rigctldUnreachable
        case .rawCommandTimedOut, .replyTimedOut: .rigctldTimeout
        case .connectionLost: .rigctldConnectionLost
        case .keyerMemoryRejected: .keyerRejected
        }
    }

    /// The error a code stands for, so a client describes it the same way
    /// the hub would; nil for the hub-side refusals.
    public init?(keyerErrorCode code: CWKeyerReply.ErrorCode) {
        switch code {
        case .rigctldNotConnected: self = .notConnected
        case .rigctldBadResponse: self = .badResponse
        case .rigctldUnreachable: self = .connectTimedOut
        case .rigctldTimeout: self = .replyTimedOut
        case .rigctldConnectionLost: self = .connectionLost
        case .keyerRejected: self = .keyerMemoryRejected
        case .badSlot, .badText, .notHolder: return nil
        }
    }
}
