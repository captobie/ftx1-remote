import FTX1Core
import Sparkle
import SwiftUI

@main
struct FTX1RemoteMacApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @Environment(\.openWindow) private var openWindow

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environmentObject(appDelegate.hub)
                .appTheme()
        }
        // The content no longer reports an ideal size (`fixedWindowMinimum`),
        // so a first launch needs one; a saved window frame still wins.
        .defaultSize(width: 1210, height: 820)
        .commands {
            CommandGroup(after: .appInfo) {
                CheckForUpdatesView(updater: appDelegate.updaterController.updater)
            }
            // In the View menu, above the toolbar items, worded like macOS's
            // own Show/Hide Toolbar.
            CommandGroup(before: .toolbar) {
                ToolButtonsMenuItem()
            }
            // A top-level menu (CommandMenu), not nested under an existing
            // one — holds APRS, the digital modes (FT8, FT4) and
            // other tools like WebSDR, each its own sibling Button/Window here.
            CommandMenu("app.tools") {
                Menu("APRS") {
                    Button("app.list") {
                        openWindow(id: "aprs-stations")
                    }
                    Button("app.messages") {
                        openWindow(id: "aprs-messages")
                    }
                    Button("app.map") {
                        openWindow(id: "aprs-map")
                    }
                    Divider()
                    Button("aprsTransmit.beaconNow") {
                        appDelegate.hub.aprsMessaging.beaconNow()
                    }
                }
                Divider()
                Button("FT8") {
                    openWindow(id: "ft8")
                }
                Button("FT4") {
                    openWindow(id: "ft4")
                }
                Button("CW") {
                    openWindow(id: "cw")
                }
                Button("RTTY/PSK") {
                    openWindow(id: "digi")
                }
                Button("FreeDV") {
                    openWindow(id: "freedv")
                }
                Button("CW Key") {
                    openWindow(id: "straight-key")
                }
                Divider()
                Button("WebSDR") {
                    openWindow(id: "websdr-follow")
                }
                Button("app.myKiwiSDR") {
                    openWindow(id: "local-sdr")
                }
            }
        }

        // APRS S.LIST/M.LIST (`MenuPageView.aprsListButton`) open these by
        // id rather than a sheet, so a station/message list can stay open
        // alongside the main window while operating.
        Window("app.aprsStations", id: "aprs-stations") {
            APRSStationListView()
                .environmentObject(appDelegate.hub.aprsStore)
                .environmentObject(appDelegate.hub.aprsMessaging)
                .environmentObject(appDelegate.hub.aprsTransmitter)
                .appTheme()
        }
        Window("app.aprsMessages", id: "aprs-messages") {
            APRSMessageListView()
                .environmentObject(appDelegate.hub.aprsStore)
                .environmentObject(appDelegate.hub.aprsMessaging)
                .environmentObject(appDelegate.hub.aprsTransmitter)
                .appTheme()
        }
        // Opened via Tools → APRS → Map above, not from
        // MenuPageView — unlike S.LIST/M.LIST, a map isn't currently one
        // of the FM/C4FM page's numbered menu buttons.
        Window("app.aprsMap", id: "aprs-map") {
            APRSMapView()
                .environmentObject(appDelegate.hub.aprsStore)
                .appTheme()
        }

        // Tools → FT8 / FT4 (Tools menu above). Injects `hub` itself, not
        // just the store (unlike the APRS windows, which only need the
        // store) — `FT8ListView` calls `hub.startDigitalDecoding(_:)`/
        // `stopDigitalDecoding(_:)` from its own onAppear/onDisappear. The
        // store is passed directly: both windows' stores are `FT8Store`s,
        // so they can't both go through the environment.
        Window("FT8", id: "ft8") {
            FT8ListView(store: appDelegate.hub.ft8Store)
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.pskReporter)
                .environmentObject(appDelegate.hub.localSDRSource)
                .appTheme()
        }
        Window("FT4", id: "ft4") {
            FT8ListView(store: appDelegate.hub.ft4Store)
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.pskReporter)
                .environmentObject(appDelegate.hub.localSDRSource)
                .appTheme()
        }

        // Tools → CW. `hub` for the MAIN/SUB picker's single-receive
        // check and the send pane's keyer controls, `cwReceiver`/`cwSender`
        // for the two panes, `cwMonitor` for the send pane's sidetone,
        // `workedStations` for worked-before; decoding
        // runs while the window is open, like FT8.
        Window("CW", id: "cw") {
            CWWindowView()
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.cwReceiver)
                .environmentObject(appDelegate.hub.webSDRSource)
                .environmentObject(appDelegate.hub.localSDRSource)
                .environmentObject(appDelegate.hub.cwSender)
                .environmentObject(appDelegate.hub.cwMonitor)
                .environmentObject(appDelegate.hub.workedStations)
                .appTheme()
        }

        // Tools → RTTY/PSK. `hub` for the SUB picker's single-receive check
        // and Rig Tones, `webSDRSource` for the WebSDR status,
        // `workedStations` for the Log QSO pane; decoding runs while the
        // window is open.
        Window("RTTY/PSK", id: "digi") {
            DigiWindowView()
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.digiReceiver)
                .environmentObject(appDelegate.hub.digiSender)
                .environmentObject(appDelegate.hub.workedStations)
                .environmentObject(appDelegate.hub.webSDRSource)
                .environmentObject(appDelegate.hub.localSDRSource)
                .appTheme()
        }

        // Tools → FreeDV (RADE V1 receive). `hub` for the SUB picker's
        // single-receive check, the two SDR sources for their status;
        // decoding runs while the window is open.
        Window("FreeDV", id: "freedv") {
            FreeDVWindowView()
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.freeDVReceiver)
                .environmentObject(appDelegate.hub.freeDVSender)
                .environmentObject(appDelegate.hub.freeDVReporter)
                .environmentObject(appDelegate.hub.webSDRSource)
                .environmentObject(appDelegate.hub.localSDRSource)
                .appTheme()
        }

        // Tools → CW Key (straight key and paddle; the id dates from before
        // the paddle). The keying itself runs whether or not this window is
        // open (`StraightKeyController`).
        Window("CW Key", id: "straight-key") {
            StraightKeyView()
                .environmentObject(appDelegate.hub.straightKey)
                .appTheme()
        }
        .windowResizability(.contentSize)

        // Tools → WebSDR. Passes `hub` in directly rather than via the
        // environment — `WebSDRFollowView` needs it in `init` to build its
        // `@StateObject` model, which subscribes to `hub.$rigState`.
        Window("WebSDR", id: "websdr-follow") {
            WebSDRFollowView(hub: appDelegate.hub)
                .appTheme()
        }

        // Tools → Local SDR: the operator's own KiwiSDR as native audio
        // (`LocalSDRModel`, no web page). `hub` passed in directly, as for
        // the WebSDR window, for the rig link; opens disconnected and
        // disconnects when closed.
        Window("app.myKiwiSDR", id: "local-sdr") {
            LocalSDRWindowView(hub: appDelegate.hub)
                .appTheme()
        }
        .windowResizability(.contentSize)
        .defaultSize(width: 900, height: 640)

        // The Mem List button under Waterfall (ContentView). `hub` to send
        // the MAIN/SUB recalls and highlight the current channels.
        Window("app.memoryChannels", id: "memory-list") {
            MemoryListView()
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.memoryList)
                .appTheme()
        }

        // CW page's PLAY button (`MenuPageView.playRecordingsButton`) opens
        // this by id, same "own window, not a sheet" treatment as the APRS
        // windows — a plain file browser, unrelated to `hub`/`RigController`.
        Window("app.recordings", id: "recordings") {
            RecordingsListView()
                .appTheme()
        }

        // Replaces the old "Settings…" button in ContentView's toolbar row —
        // this scene type is what puts it in the app menu (⌘,) instead,
        // matching standard Mac app conventions.
        Settings {
            SettingsView(updater: appDelegate.updaterController.updater)
                .environmentObject(appDelegate.hub)
                .environmentObject(appDelegate.hub.wavelogRadio)
                .environmentObject(appDelegate.hub.wavelogTuner)
                .appTheme()
        }
        .windowResizability(.contentMinSize)
    }
}

/// View → Show/Hide Tool Buttons: the row of tool buttons beside Connect.
/// Its own view so the title follows the setting — an `@AppStorage` on the
/// `App` itself doesn't re-evaluate the menu.
private struct ToolButtonsMenuItem: View {
    @AppStorage(ContentView.showToolButtonsKey) private var showToolButtons = true

    var body: some View {
        Button(showToolButtons ? "app.hideToolButtons" : "app.showToolButtons") {
            showToolButtons.toggle()
        }
    }
}
