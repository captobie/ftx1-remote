# Spanish/German translation review

Phase 2 of localization (2026-10-27) added `es` and `de` to every String
Catalog. The translations were machine-written and haven't been reviewed by a
native speaker yet. This list covers the choices a native speaker
(ideally a ham) should check first. Everything else is a straight
translation.

Conventions used throughout:

- **No Sie/du, no tú/usted.** German uses the infinitive ("Rufzeichen
  eintragen", "Zum Senden gedrückt halten"). Spanish uses the infinitive
  or an impersonal form ("Introducir el indicativo…"). "Your callsign"
  became "Eigenes Rufzeichen" / "Indicativo propio".
- **Radio terms stay English**: MAIN/SUB, VFO, PTT, MOX, BK-IN, CW, SSB,
  APRS, QSO, WPM, CAT, SWR, ALC, RF, Notch, Shift, Contour, APF, Squelch,
  Break-in, Keyer, Paddle, the rig's own menu labels (CW SETTING → MODE CW
  → PC KEYING …), and product names (Wavelog, MacLoggerDX, KiwiSDR,
  WebSDR, OpenWebRX, PSK Reporter, Tailscale, rigctld, Hamlib).
- **"Settings"** = "Einstellungen" / "Ajustes" (Apple's own words on
  macOS and iOS). The Settings tabs are translated, and every "Settings →
  X" path in other strings uses the translated tab name.
- Frequencies always stay in dotted form (`FrequencyFormat`), whatever
  the language.

## Terms used throughout — check these first

| English | German | Spanish | Why it's a judgment call |
|---|---|---|---|
| rig | Gerät / Funkgerät | equipo | de: "Gerät" in running text, "Funkgerät" where it stands alone. es: "equipo" is the usual ham word in Spain; Latin America also says "radio" or "rig". |
| Their call | Gegenstation | Corresponsal | A short field label. es "corresponsal" is the QSO partner; "Indicativo del corresponsal" would be clearer but long. |
| grid square | Locator | cuadrícula | de hams say "Locator" (QTH-Locator). es: Spain often says "locator", the Americas "grid"; "cuadrícula" is neutral but less common. |
| Logbook (Settings tab) | Logbuch | Libro de guardia | es: "libro de guardia" is the traditional term but long for a tab; "Log" or "Registro" are alternatives. |
| log (verb) | loggen | registrar | de "loggen" is ham slang; "eintragen" is the formal alternative. |
| keyer | Keyer | keyer | Kept English in both. Alternatives: de "Elbug", es "manipulador (electrónico)". |
| keying / keying port | Tastung / Tastport | manipulación / puerto de manipulación | |
| key interface | Tasten-Interface | interfaz de llave | |
| straight key | Handtaste | llave vertical | |
| armed / disarm | scharf / entschärfen | armado / desarmar | de "scharf schalten" sounds like weapons; "aktiviert/deaktiviert" is a softer option. |
| sidetone | Mithörton | tono local | |
| Monitor (send-pane button) | Mithören | Monitor | |
| Transmit / Enable Transmit | Senden / Senden erlauben | transmisión / Permitir transmisión | |
| Transmit disabled | Senden gesperrt | Transmisión desactivada | |
| memory scan / Scan | Speicherscan / Scan | exploración de memorias / Explorar | es "exploración" vs "escaneo". |
| Skip | Überspringen | Saltar | |
| Memory mode | Speichermodus | modo memoria | |
| Waterfall | Wasserfall | Cascada | |
| Hub (Mac/desktop hub) | Mac-Hub / Desktop-Hub | hub del Mac / hub de escritorio | Kept "hub". |
| Pi direct | Pi direkt | Pi directo | |
| Phone / Data (emissions) | Sprechfunk / Daten | Fonía / Datos | |
| Privileges (license) | Berechtigungen | Privilegios | |
| Custom (license table) | Eigene | Personalizado | |
| clarifier (CLAR) / offset | Clarifier / Versatz | clarificador / desplazamiento | Added 2026-11-28. The button stays "CLAR" (the rig's own label); de hams say "Clarifier" or "RIT", es "clarificador". CLEAR = LÖSCHEN / BORRAR. |
| Polling (Settings tab) | Abfrage | Sondeo | |
| prosigns | Betriebszeichen | prosignos | |
| Done (sheet button) | Fertig | OK | Apple's macOS/iOS Spanish uses "OK" for Done; "Listo" is the alternative. |

## Individual strings

| Key | English | Choice | Note |
|---|---|---|---|
| `cwLogPane.on` | On (the QSO's start time) | de "Beginn", es "Inicio" | The English means "time on". |
| `settings.homeFreq` | Home Freq | de "HOME-Freq.", es "Frec. HOME" | Kept the rig's HOME key name. |
| `content.memList` | Mem List | de "Speicherliste", es "Lista mem." | A narrow button; check that it fits on the Mac. |
| `common.utility` | Utility (band-segment kind) | de "Funkdienste", es "Servicios" | Means non-amateur, non-broadcast services. |
| `memoryList.shift` | Shift (repeater offset column) | de "Ablage", es "Desplaz." | de "Ablage" is the usual repeater term. Not the IF-shift control, which stays "Shift". |
| `filterWidthControl.width` / `ifShiftControl.center` | Width / Center | de "Breite"/"Mitte", es "Ancho"/"Centro" | Translated, while Notch/Shift/Contour stay English. Maybe keep these English too, to match the rig's front panel. |
| `cwReceiverControls.rigPitch` | Rig Pitch | de "Pitch des Geräts", es "Tono del equipo" | de keeps "Pitch" (the rig's KEY PITCH). |
| `straightKey.invertedPolarityLineCleared` | line cleared = key down | de "Leitung inaktiv", es "línea desactivada" | RTS/DTR "cleared". |
| `straightKey.holdingTheLineUp` | Holding the line up | de "Leitung wird offen gehalten", es "Manteniendo la línea liberada" | Means "kept un-keyed". |
| `licenseSettingsTab.blocksPttMoxAntenna` | …you remain responsible… | de "bleibt der Funkamateur verantwortlich", es "sigue siendo del operador" | Changed to the third person to avoid addressing the reader. |
| `licenseSettingsTab.47Cfr97301` | Line A exclusion | de "Ausschluss nach Line A", es "exclusión de la Línea A" | A US legal term. |
| `cwWindow.webSDRIsSilentCheck` | macOS privacy pane path | de "Datenschutz & Sicherheit → Bildschirm- & Systemaudioaufnahme", es "Privacidad y seguridad → Grabación de pantalla y audio del sistema" | Check against the current macOS wording in each language. |
| `privilegePresets.us*` | US Extra/General/… | "USA …" / "EE. UU. …" | License class names kept in English. |
| `themePresets.*` | Dusty Rose, Icy Mint, Glossy Black | de "Altrosa", "Eisminze", "Glanzschwarz"; es "Rosa empolvado", "Menta helada", "Negro brillante" | Free renderings of the theme names. |
| `settings.appearanceSettings.themeDefault` | Theme Default | de "Wie im Thema", es "Predeterminado del tema" | |
| `ft8List.idle` | Idle | de "Untätig", es "Inactivo" | de "Bereit" is an alternative. |
| `pttButton.pushToTalk` | Push to talk (accessibility) | de "Sprechtaste", es "Pulsar para hablar" | |
| `settings.macLoggerDX.logSummary` | N QSOs, N calls | es plural "QSO" unchanged | Spanish usually leaves acronyms unchanged in the plural. de "QSOs". |
| `common.readyMemoryRigKeyer` | Ready — rig keyer, memory N | de "Bereit – Keyer des Geräts, Speicher N", es "Listo: keyer del equipo, memoria N" | Shown until the rig's keyer speed has been read; `common.readyMemoryWpm` once it has. |

## Not translated, on purpose

Format-only keys (`%lld Hz`, `%@ · %@`, …) are copied unchanged. The Mac's
`CFBundleName` stays "FTX1RemoteMac". The logbook target line ("To
MacLoggerDX + Wavelog") gets a translated "To %@" ("An %@" / "A %@").

# Italian/French translation review

Phase 3 of localization (2026-11-14) added `it` and `fr` to every String
Catalog and to the Windows `Strings.it.resx`/`Strings.fr.resx`. Like es/de,
they were machine-written and haven't been reviewed by a native speaker yet.

Conventions, the same as es/de:

- **Impersonal infinitive**, no tu/Lei, no tu/vous: "Scegliere l'ingresso
  audio…" / "Choisir l'entrée audio…". Button labels and tooltips that
  describe an action use the Italian imperative ("Salva", "Scansiona…"),
  as Apple's own Italian does; French uses the infinitive throughout
  ("Enregistrer", "Balayer…").
- **Radio terms stay English** (the same list as above).
- **"Settings"** = "Impostazioni" (Apple and Windows) / "Réglages" on the
  Mac and iPad, "Paramètres" on Windows (each platform's own word; the
  script swaps them for the Windows file). "Done" = "Fine" / "OK".
- **French typography**: a no-break space (U+00A0) before ":" and inside
  « », a narrow no-break space (U+202F) before ";", "?" and "!". Italian
  uses «» with no spaces.
- Frequencies always stay in dotted form, whatever the language.

## Terms used throughout — check these first

| English | Italian | French | Why it's a judgment call |
|---|---|---|---|
| rig | apparato | poste | it: "apparato" is the usual ham word; "radio" also heard. fr: "poste" (or "transceiver"/"TRX"). |
| Their call | Corrispondente | Correspondant | Short field label for the QSO partner. |
| grid square | locatore | locator | fr hams say "locator"; it "locatore" (or "QTH locator"). |
| Logbook (Settings tab) / log | Log | Journal | it hams say "log"; fr "journal de trafic", shortened to "Journal". |
| clarifier (CLAR) / offset | clarifier / scostamento | clarifier / écart | Added 2026-11-28. The button stays "CLAR"; CLEAR = AZZERA / EFFACER. |
| log (verb) | registrare | enregistrer | fr "enregistrer" also means "save" and "record"; "loguer" is the slang alternative. |
| worked before | già collegato | déjà contacté | |
| keyer | keyer | keyer | Kept English. Alternatives: it "manipolatore elettronico", fr "manipulateur électronique". |
| straight key / key | tasto verticale / tasto | manipulateur droit / manipulateur | fr "pioche" is the ham slang for a straight key. |
| keying | manipolazione | manipulation | |
| armed / disarm | armato / disarmare | armé / désarmer | |
| sidetone | tono locale | tonalité locale | Alternatives: it "nota di controllo", fr "tonalité d'écoute". |
| Monitor (send-pane button) | Monitor | Écoute | |
| Transmit / Enable Transmit | Trasmissione / Consenti trasmissione | Émission / Autoriser l'émission | |
| memory scan / Scan | scansione memorie / Scansione | balayage des mémoires / Balayer | |
| Skip | Salta | Sauter | |
| Memory mode | modo memoria | mode mémoire | |
| Waterfall | Cascata | Cascade | Many hams just say "waterfall" in both languages. |
| meter (S/PO/SWR) | strumento | indicateur | |
| tune (the rig) | sintonizzare | accorder | fr "accorder" is also the antenna-tuner word; "régler la fréquence" is the alternative. |
| Antenna tuning / TUNE | accordo d'antenna | accord d'antenne / boîte d'accord | |
| beacon (APRS) | beacon | balise | |
| Hub (Mac/desktop hub) | hub del Mac / hub desktop | hub du Mac / hub de bureau | |
| Pi direct | Pi diretto | Pi direct | |
| Phone / Data (emissions) | Fonia / Dati | Phonie / Données | |
| Polling (Settings tab) | Interrogazione | Interrogation | |
| prosigns | prosegni | procédures | fr "procédures" is unusual; "prosignes" is the alternative. |
| RF power | potenza RF | puissance RF | fr hams usually say "puissance HF"; kept RF for consistency with the rig's RF POWER label. |
| Devices (Settings tab) | Dispositivi | Appareils | |

## Individual strings

| Key | English | Choice | Note |
|---|---|---|---|
| `cwLogPane.on` | On (time on) | it "Inizio", fr "Début" | |
| `content.memList` | Mem List | it "Elenco mem.", fr "Liste mém." | A narrow button; check it fits on the Mac. |
| `common.utility` | Utility | it/fr "Servizi"/"Services" | |
| `memoryList.shift` | Shift (repeater offset) | it "Shift", fr "Décalage" | it hams say "shift" for the repeater offset. |
| `themePresets.*` | Dusty Rose, Glossy Black, Icy Mint | it "Rosa antico", "Nero lucido", "Menta ghiacciata"; fr "Vieux rose", "Noir brillant", "Menthe glacée" | Free renderings. |
| `privilegePresets.us*` | US Extra/General/… | "USA …" / "États-Unis …" | Class names kept English. |
| `cwWindow.webSDRIsSilentCheck`, `macLocation.denied` | macOS privacy pane paths | it "Impostazioni di Sistema → Privacy e sicurezza → …", fr "Réglages Système → Confidentialité et sécurité → …" | Check against the current macOS wording. |
| Windows firewall/microphone paths | Windows Security / Settings paths | it "Sicurezza di Windows → Firewall e protezione della rete", fr "Sécurité Windows → Pare-feu et protection du réseau" | Check against current Windows wording. |
| `pttButton.pushToTalk` | Push to talk | it "Premi per parlare", fr "Appuyer pour parler" | |
| `settings.audioSettings.squelchHangTime` | Squelch tail | it "Coda dello squelch", fr "Traîne du squelch" | |

# iPad SDR pane (2026-11-26)

New strings for the iPad's SDR pane, in all four languages, machine-written
like the rest. Everything else the pane shows reuses the Mac's MyKiwiSDR and
WebSDR window strings, already listed above. "SDR", "MyKiwiSDR" and "WebSDR"
stay English.

| Key | English | German | Spanish | Italian | French |
|---|---|---|---|---|---|
| `sdrPane.split` | Split screen: SDR beside the rig controls | Geteilter Bildschirm: SDR neben der Gerätesteuerung | Pantalla dividida: SDR junto a los controles del equipo | Schermo diviso: SDR accanto ai comandi dell'apparato | Écran partagé : SDR à côté des commandes du poste |
| `sdrPane.leaveSplit` | Leave split screen | Geteilten Bildschirm beenden | Salir de la pantalla dividida | Esci dallo schermo diviso | Quitter l'écran partagé |
| `sdrPane.address` | KiwiSDR address (host:port) | KiwiSDR-Adresse (Host:Port) | Dirección del KiwiSDR (host:puerto) | Indirizzo del KiwiSDR (host:porta) | Adresse du KiwiSDR (hôte:port) |
| `sdrPane.receiverSettings` | Receiver settings | Empfängereinstellungen | Ajustes del receptor | Impostazioni del ricevitore | Réglages du récepteur |
| `kiwiSDRDirectory.setYourGridSquareIPad` | Set your grid square under CW → Macros → Station to sort by distance. | Eigenen Locator unter CW → Makros → Station eintragen, … | Introducir la cuadrícula propia en CW → Macros → Estación … | Impostare il locatore proprio in CW → Macro → Stazione … | Saisir son locator dans CW → Macros → Station … |

Judgment calls: "split screen" follows Apple's own Split View wording in
each language rather than a ham term; "rig controls" uses the shared "rig"
term (Gerät / equipo / apparato / poste). The grid path names the iPad's CW
Macros sheet sections as they appear there.

# DX spots on the MyKiwiSDR waterfall (2026-11-29)

New strings for the Spots switch (Mac, iPad, Windows), in all four languages,
machine-written like the rest. "Spots", "DX cluster" and "telnet" stay as
hams write them (Italian "Spot"); "node" is Knoten / nodo / nodo / nœud.

| Key | English | German | Spanish | Italian | French |
|---|---|---|---|---|---|
| `localSDR.spots.toggle` | Spots | Spots | Spots | Spot | Spots |
| `localSDR.spots.tune` | Tune Here | Hierher abstimmen | Sintonizar aquí | Sintonizza qui | Se caler ici |
| `localSDR.spots.noneInView` | No spots in view | Keine Spots im Bild | Ningún spot a la vista | Nessuno spot in vista | Aucun spot visible |
| `localSDR.spots.problem.password` | %@ asks for a password; pick a node that doesn't | %@ verlangt ein Passwort; einen Knoten ohne Passwort wählen | %@ pide una contraseña; elegir un nodo que no la pida | %@ chiede una password; scegliere un nodo che non la chieda | %@ demande un mot de passe ; choisir un nœud qui n'en demande pas |
| `settings.devices.dxCluster` | DX Cluster | DX-Cluster | DX cluster | DX cluster | DX cluster |

Judgment calls: the toggle help quotes the window's own "Tune rig" switch
label in each language. Windows French uses "Paramètres" for Settings, as
elsewhere there.

# KiwiSDR stations map (2026-12-08)

New strings for the List/Map switch in the KiwiSDR stations list (Mac:
`kiwiSDRDirectory.*`; Windows: `webSdrStationsWindow.*`), machine-written.

| Key | English | German | Spanish | Italian | French |
|---|---|---|---|---|---|
| `layout` (Mac only, picker label) | Layout | Ansicht | Diseño | Visualizzazione | Affichage |
| `layoutList` / `layoutMap` | List / Map | Liste / Karte | Lista / Mapa | Elenco / Mappa | Liste / Carte |
| `mapHome` | Home | Eigener Standort | Ubicación propia | Posizione propria | Position propre |
| `mapCloseCard` (Mac only) | Close | Schließen | Cerrar | Chiudi | Fermer |
| `mapNoPositionNote` | Stations without a position aren't on the map | Stationen ohne Position fehlen auf der Karte | Las estaciones sin posición no aparecen en el mapa | Le stazioni senza posizione non compaiono sulla mappa | Les stations sans position ne figurent pas sur la carte |
| `mapPageFailed` (Windows only) | The map page couldn't load ({0}). | Die Kartenseite konnte nicht geladen werden ({0}). | No se pudo cargar la página del mapa ({0}). | Impossibile caricare la pagina della mappa ({0}). | Impossible de charger la page de la carte ({0}). |

Judgment calls: "Home" is the operator's own location (grid square), not a
home screen, hence "own position" wording rather than Start/Inicio. On
Windows the footer note starts lower-case, as it follows "·" there.

# Profiles (2026-12-16)

New strings for the Profiles window (Mac `profiles.*`, `app.profiles`,
`content.tools.profilesHelp`; Windows `profiles.*`, `common.ok`),
machine-written. SET-menu group names and setting labels stay English, like
the rig's own menus.

| English | German | Spanish | Italian | French |
|---|---|---|---|---|
| Profiles | Profile | Perfiles | Profili | Profils |
| New Snapshot… | Neue Momentaufnahme… | Nueva instantánea… | Nuova istantanea… | Nouvel instantané… |
| Apply… | Anwenden… | Aplicar… | Applica… | Appliquer… |
| Update from Radio | Vom Gerät aktualisieren | Actualizar desde el equipo | Aggiorna dall’apparato | Actualiser depuis l’appareil |
| Undo Last Apply… | Letztes Anwenden rückgängig… | Deshacer última aplicación… | Annulla ultima applicazione… | Annuler la dernière application… |
| Before last apply | Vor dem letzten Anwenden | Antes de la última aplicación | Prima dell’ultima applicazione | Avant la dernière application |
| Operating state | Betriebszustand | Estado de operación | Stato operativo | État de fonctionnement |
| Function settings | Funktionseinstellungen | Ajustes de funciones | Impostazioni delle funzioni | Réglages des fonctions |

Judgment calls: "snapshot" is Momentaufnahme/instantánea; "Apply" is used
for writing a profile to the radio. The counted strings are worded as
"Settings written: N" rather than with plural forms.

# Linux app: Modes menu and Station settings (2026-12-30)

New strings `desktopModes.*` and `desktopSettings.stationHelp`, machine-written.

| English | German | Spanish | Italian | French |
|---|---|---|---|---|
| Modes | Betriebsarten | Modos | Modi | Modes |

Judgment calls: "Modes" opens the windows for CW and, later, the digital modes.

# Linux app: logbook (2026-12-30)

New strings `desktopLog.*`, machine-written.

| English | German | Spanish | Italian | French |
|---|---|---|---|---|
| Log file | Logdatei | Archivo del log | File del log | Fichier du log |
| Import ADIF… | ADIF importieren… | Importar ADIF… | Importa ADIF… | Importer ADIF… |

## iPad CW key (2026-12-30)

| Key | German | Spanish | Italian | French |
|---|---|---|---|---|
| Key (button) | Taste | Manipulador | Tasto | Manip |
| Sidetone | Mithörton | Tono local | Nota di ascolto | Tonalité locale |

Also new: the button's VoiceOver label and the window's footer
(`cwKey.open`, `cwKey.footer`). Rig menu names stay English.
