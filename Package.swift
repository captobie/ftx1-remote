// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "FTX1Core",
    // English is the development language; UI strings live in each
    // target's Localizable.xcstrings and are looked up with `bundle: .module`.
    defaultLocalization: "en",
    platforms: [
        .macOS("15.0"),
        .iOS("18.0")
    ],
    products: [
        // The shared logic layer consumed by both the Mac (server/hub) app
        // and the iOS/iPadOS (client) apps.
        .library(
            name: "FTX1Core",
            targets: ["FTX1Core"]
        ),
        // FT8/FT4 decoding, shared by the Mac and the iPad — kept separate
        // from FTX1Core so the iPhone (which also builds FTX1Core) doesn't
        // carry a C DSP library it never uses.
        .library(
            name: "FT8Kit",
            targets: ["FT8Kit"]
        ),
        // The CW receiver on CWKit (`captobie/cwdecode`), shared by the Mac
        // and the iPad. Separate from FTX1Core for the same reason as
        // FT8Kit: the iPhone doesn't decode CW and shouldn't carry the
        // Core ML model.
        .library(
            name: "FTX1CW",
            targets: ["FTX1CW"]
        ),
        // RTTY and PSK31/63, shared by the Mac and the iPad. Our own
        // demodulators (fldigi is GPL), separate from FTX1Core so the
        // iPhone doesn't carry them.
        .library(
            name: "FTX1Digi",
            targets: ["FTX1Digi"]
        ),
        // FreeDV RADE V1 (the Mac's Tools → FreeDV and the iPad's FreeDV
        // window). A prebuilt static library (Vendor/rade,
        // Scripts/build-rade.sh) with macOS, iOS arm64 and arm64 Simulator
        // slices only, so the iPhone app doesn't link it.
        .library(
            name: "FreeDVKit",
            targets: ["FreeDVKit"]
        ),
    ],
    dependencies: [
        // CWKit. The Mac app target also names it in the Xcode project;
        // keep the two requirements compatible.
        .package(url: "https://github.com/captobie/cwdecode", .upToNextMinor(from: "0.2.1")),
    ],
    targets: [
        .target(
            name: "FTX1Core",
            dependencies: [],
            // DSEG7 Classic (SIL OFL, DSEG-LICENSE.txt) for the VFO boxes'
            // 7-segment digits — see `VFODigitFonts`.
            resources: [.copy("Resources/Fonts"), .process("Resources/Localizable.xcstrings")]
        ),
        .target(
            name: "FTX1CW",
            dependencies: ["FTX1Core", .product(name: "CWKit", package: "cwdecode")],
            resources: [.process("Resources/Localizable.xcstrings")]
        ),
        .testTarget(
            name: "FTX1CoreTests",
            dependencies: ["FTX1Core"]
        ),
        .target(
            name: "FTX1Digi",
            dependencies: ["FTX1Core"],
            resources: [.process("Resources/Localizable.xcstrings")]
        ),
        .testTarget(
            name: "FTX1DigiTests",
            dependencies: ["FTX1Digi"]
        ),
        // Vendored decode-only subset of kgoba/ft8_lib (MIT) + kissfft
        // (BSD-3-Clause) — see Sources/CFT8Lib/LICENSE-ft8lib.txt and
        // Sources/CFT8Lib/fft/LICENSE-kissfft.txt. -Wno-everything silences
        // warnings in third-party code we don't want to edit; safe here
        // since this package is only ever opened as the local/root package,
        // never as a transitive dependency of another SPM package.
        .target(
            name: "CFT8Lib",
            publicHeadersPath: ".",
            cSettings: [
                .unsafeFlags([
                    "-Wno-everything",
                    // common/monitor.c hardcodes `#define LOG_LEVEL LOG_INFO`
                    // before including ft8/debug.h, so it always logs "Block
                    // size = ...", "N_FFT = ...", etc. to stderr on every
                    // monitor_init — fine for ft8_lib's own CLI demo, not for
                    // a live decoder running every 15s in this app. Predefine
                    // LOG_PRINTF as a no-op so debug.h's own `#ifndef
                    // LOG_PRINTF` guard skips its default fprintf definition,
                    // silencing this without editing the vendored source.
                    "-DLOG_PRINTF(...)=",
                ])
            ]
        ),
        .target(
            name: "FT8Kit",
            dependencies: ["CFT8Lib", "FTX1Core"]
        ),
        // rade_c (BSD-2) + Opus's FARGAN (BSD-3) + freedv-backend's callsign
        // decoder (BSD-2) behind Scripts/rade/ftx1_rade.h, static
        // libraries built by Scripts/build-rade.sh (pinned commits, sha256s).
        // Licences: Vendor/rade/LICENSE-*.txt. macOS, iOS arm64 and the arm64 Simulator.
        .binaryTarget(
            name: "CFTX1Rade",
            path: "Vendor/rade/FTX1Rade.xcframework"
        ),
        .target(
            name: "FreeDVKit",
            dependencies: ["CFTX1Rade", "FTX1Core"],
            resources: [.process("Resources/Localizable.xcstrings")]
        ),
        .testTarget(
            name: "FreeDVKitTests",
            dependencies: ["FreeDVKit"],
            resources: [.copy("Resources")]
        ),
        .testTarget(
            name: "FT8KitTests",
            dependencies: ["FT8Kit", "CFT8Lib"],
            resources: [.copy("Resources")]
        ),
    ]
)
