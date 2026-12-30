namespace FTX1RemoteWindows.Tests.RigRecording;

/// One recording: the state the radio is in at Connect, then steps.
///   "set_freq 14074000"   a hub command (name, then its JSON value)
///   "@panel swap"         something done at the radio (FakeRig.FrontPanel)
///   "@drop link"          rigctld's connections close
///   "@close window"       the app's window closes (last step only)
/// PollIntervalMs is longer where a keyer stop is involved: the app checks
/// it for a second or more, which has to fit between two polls.
/// After each step the recording has what the app sent for it, then the
/// next poll, then ("=") what changed in the state it pushes to hub clients.
internal sealed record RigScenario(string Name, string[] AtStart, string[] Steps, int SlowPollEvery = 60, int PollIntervalMs = 2000);

internal static class RigScenarios
{
    public static readonly RigScenario[] All =
    [
        // Connect and polls, by what the radio is doing. Every 3rd is slow.
        new("poll-vfo", [], ["@panel main fm", "@panel main c4fm", "@drop link"], SlowPollEvery: 3),
        new("poll-memory", ["main memory", "sub memory"], ["@panel swap", "@panel tx sub"], SlowPollEvery: 3),
        new("poll-split", ["split"], ["swap_active_vfo", "set_split false"], SlowPollEvery: 3),
        new("poll-single-receive", ["single receive"], ["swap_active_vfo", "set_filter_side 1"], SlowPollEvery: 3),
        new("poll-keyed", [], ["@panel key", "@panel unkey"], SlowPollEvery: 3),

        new("vfo", [],
        [
            "set_freq 14074000", "set_secondary_freq 146940000", "set_mode \"PKTUSB\"", "set_mode \"C4FM\"",
            "set_mode \"USB\"", "set_secondary_mode \"C4FM\"", "set_secondary_mode \"FM\"",
            "set_band \"20m\"", "set_band \"2m\"", "swap_active_vfo", "@panel swap",
            "set_tx_side 1", "set_freq 7074000", "set_secondary_freq 145500000", "set_mode \"LSB\"", "set_tx_side 0",
            "set_split true", "set_secondary_freq 7079000", "swap_active_vfo", "set_split false",
            "set_power 0.25", "set_audio_channels_swapped true",
        ]),
        new("memory", [],
        [
            "set_memory_channel 2", "set_vfo_memory_mode true", "step_memory_channel true", "step_memory_channel false",
            "set_vfo_memory_mode false", "set_sub_memory_channel 1", "set_sub_vfo_memory_mode true",
            "step_sub_memory_channel true", "step_sub_memory_channel false", "set_sub_vfo_memory_mode false",
            "recall_memory_channel {\"channel\":7,\"sub\":true}", "recall_memory_channel {\"channel\":12,\"sub\":false}",
            "swap_active_vfo", "set_vfo_memory_mode false", "refresh_memory_list",
        ]),
        new("memory-scan", ["main memory", "sub memory"],
        [
            "set_memory_scan {\"direction\":\"up\",\"side\":1}", "@panel scan pauses",
            "set_memory_scan {\"direction\":\"up\",\"side\":1}", "set_memory_scan {\"direction\":\"off\",\"side\":1}",
            "set_memory_scan {\"direction\":\"down\",\"side\":0}", "set_agc 1", "set_memory_channel 4",
            "@panel scan sub", "@panel scan stops",
            "set_memory_scan {\"direction\":\"up\",\"side\":1}", "swap_active_vfo",
        ]),
        new("menu", [],
        [
            "set_break_in false", "set_keyer true", "set_cw_speed 18", "set_cw_pitch 700", "set_bk_delay 300",
            "set_cw_spot false", "zero_in", "set_moni_level 50", "select_cw_message_channel 2",
            "set_cw_message_recording false", "set_att true", "set_preamp 2", "set_tuner true",
            "set_display_contrast 10", "set_display_dimmer 15", "set_display_level -5.5", "set_display_peak 2",
            "set_display_marker true", "set_display_color 10",
        ]),
        new("menu-2", [],
        [
            "set_mic_gain 50", "set_amc_level 30", "set_vox false",
            "set_vox_gain 40", "set_vox_delay 500", "set_dnf true", "set_agc 2", "set_mic_eq false", "set_proc_level 25",
            "set_nb_level 3", "set_dnr_level 4", "set_ant_select 1", "set_txw false", "set_squelch_type 1",
            "set_tone_freq 12", "set_dcs_code 3", "set_repeater_shift 2", "set_aprs_beacon_type 0",
            "set_fm_channel_step 5", "set_menu_item {\"p1\":6,\"p2\":1,\"p3\":3,\"rawValue\":\"1\"}",
        ]),
        new("filter", [],
        [
            "set_filter_width 9", "set_if_shift -120", "set_notch true", "set_notch_freq 1500", "set_apf true",
            "set_apf_offset -20", "set_narrow true", "set_mode \"USB\"", "set_contour false", "set_contour_freq 800",
            "set_filter_side 1", "set_narrow true", "set_filter_side 0",
            "set_clarifier_offset {\"hz\":-150,\"side\":0}", "set_clarifier_rx {\"on\":true,\"side\":0}",
            "set_clarifier_tx {\"on\":true,\"side\":0}", "set_clarifier_offset {\"hz\":50,\"side\":1}",
        ]),
        new("transmit", [],
        [
            "ptt true", "set_clarifier_offset {\"hz\":100,\"side\":0}", "ptt false",
            "set_mox true", "set_mox false", "trigger_antenna_tune",
            "play_cw_message 3", "play_cw_text_memory 1", "play_cw_text_memory 0",
        ], PollIntervalMs: 4000),
        new("transmit-refused", [],
        [
            // Outside the bands, then locked.
            "set_freq 13900000", "ptt true", "set_mox true", "play_cw_text_memory 1", "set_freq 14047500",
            "ptt true", "set_transmit_enabled false", "ptt true", "trigger_antenna_tune",
        ], PollIntervalMs: 4000),
        new("lock-during-keyer", [], ["play_cw_text_memory 1", "set_transmit_enabled false"], PollIntervalMs: 4000),
        new("scan-then-key", ["main memory", "sub memory"],
        [
            "set_memory_scan {\"direction\":\"up\",\"side\":1}", "ptt true", "ptt false",
        ]),
        new("close-while-keyed", [], ["ptt true", "@close window"]),
        new("close-while-receiving", [], ["@close window"]),
    ];
}
