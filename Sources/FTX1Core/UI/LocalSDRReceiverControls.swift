import SwiftUI

/// MyKiwiSDR's AGC, noise blanker and noise filter (the Mac window's
/// collapsed Receiver section, the iPad pane's Receiver sheet). Each row is
/// one group; a control that wouldn't do anything isn't shown.
public struct LocalSDRReceiverControls: View {
    @ObservedObject var model: LocalSDRModel
    /// Each group's sliders and switches on their own lines under its
    /// switch or picker, for a narrow column (the Mac's Integrated View).
    private let stacked: Bool

    public init(model: LocalSDRModel, stacked: Bool = false) {
        self.model = model
        self.stacked = stacked
    }

    /// One group: the lead control, then its details beside it or, when
    /// `stacked`, underneath.
    @ViewBuilder
    private func group(@ViewBuilder lead: () -> some View, @ViewBuilder details: () -> some View) -> some View {
        if stacked {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 14) { lead() }
                details()
            }
        } else {
            HStack(spacing: 14) {
                lead()
                details()
                Spacer(minLength: 0)
            }
        }
    }

    private typealias Settings = KiwiReceiverSettings

    public var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if model.isRTL {
                rtlGainRow
                correctionRow
                squelchRow
            } else {
                agcRow
                blankerRow
                filterRow
            }
        }
    }

    /// An RTL-SDR has none of the Kiwi's controls; its tuner gain instead
    /// (automatic, or one of the R820T's 29 steps). The audio AGC is always
    /// on in SSB/CW/AM.
    private var rtlGainRow: some View {
        group {
            Toggle(isOn: Binding(get: { model.rtlGainTenthsDB == nil },
                                 set: { auto in model.setRTLGain(tenthsDB: auto ? nil : LocalSDRModel.defaultRTLGainTenthsDB) })) {
                Text("localSDR.receiver.rtlAutoGain", bundle: .module).lineLimit(1).fixedSize()
            }
            .toggleStyle(.switch)
            .help(Text("localSDR.receiver.rtlAutoGainHelp", bundle: .module))
            .fixedSize()
        } details: {
            if let tenths = model.rtlGainTenthsDB {
                let gains = RTLTCPProtocol.r820tGains
                slider(String(localized: "localSDR.receiver.rtlGain", bundle: .module),
                       value: Binding(get: { Double(Self.nearestIndex(of: tenths)) },
                                      set: { model.setRTLGain(tenthsDB: gains[Int($0.rounded())]) }),
                       range: 0...Double(gains.count - 1), step: 1,
                       readout: String(format: "%.1f dB", locale: Locale(identifier: "en_US_POSIX"),
                                       Double(tenths) / 10))
            }
        }
    }

    /// The dongle's frequency correction, stepped live while watching a
    /// known signal land on the dial.
    private var correctionRow: some View {
        group {
            Text("localSDR.receiver.rtlPPM", bundle: .module)
                .lineLimit(1).fixedSize()
                .help(Text("localSDR.receiver.rtlPPMHelp", bundle: .module))
        } details: {
            Stepper(value: $model.rtlPPM, in: LocalSDRModel.rtlPPMRange) {
                Text(verbatim: "\(model.rtlPPM) ppm").font(.caption.monospacedDigit())
            }
            .fixedSize()
        }
    }

    /// The FM/WFM noise squelch: 0 = off (always open).
    private var squelchRow: some View {
        group {
            Text("localSDR.receiver.fmSquelch", bundle: .module)
                .lineLimit(1).fixedSize()
                .help(Text("localSDR.receiver.fmSquelchHelp", bundle: .module))
        } details: {
            slider(String(localized: "localSDR.receiver.squelchLevel", bundle: .module),
                   value: $model.fmSquelch, range: 0...1, step: 0.05,
                   readout: model.fmSquelch <= 0
                       ? String(localized: "localSDR.receiver.squelchOff", bundle: .module)
                       : String(format: "%d%%", locale: Locale(identifier: "en_US_POSIX"),
                                Int((model.fmSquelch * 100).rounded())))
        }
    }

    private static func nearestIndex(of tenths: Int) -> Int {
        let gains = RTLTCPProtocol.r820tGains
        return gains.indices.min { abs(gains[$0] - tenths) < abs(gains[$1] - tenths) } ?? 0
    }

    private var agcRow: some View {
        group {
            Toggle(isOn: bind(\.agc)) { Text(verbatim: "AGC").lineLimit(1).fixedSize().frame(minWidth: 34, alignment: .leading) }
                .toggleStyle(.switch)
                .help(Text("localSDR.receiver.agcHelp", bundle: .module))
                .fixedSize()
        } details: {
            if model.receiver.agc {
                slider(String(localized: "localSDR.receiver.threshold", bundle: .module), value: intBinding(\.threshold), range: range(Settings.thresholdRange),
                       step: 1, readout: "\(model.receiver.threshold) dB")
                slider(String(localized: "localSDR.receiver.decay", bundle: .module), value: intBinding(\.decay), range: range(Settings.decayRange),
                       step: Double(Settings.decayStep), readout: "\(model.receiver.decay) ms")
            } else {
                slider(String(localized: "localSDR.receiver.manualGain", bundle: .module), value: intBinding(\.manualGain), range: range(Settings.manualGainRange),
                       step: 1, readout: "\(model.receiver.manualGain) dB")
            }
        }
    }

    private var blankerRow: some View {
        group {
            Text(verbatim: "NB").lineLimit(1).fixedSize().frame(minWidth: 34, alignment: .leading)
            Picker(String(localized: "localSDR.receiver.noiseBlanker", bundle: .module), selection: bind(\.noiseBlanker)) {
                Text("localSDR.receiver.off", bundle: .module).tag(Settings.NoiseBlanker.off)
                Text("localSDR.receiver.standard", bundle: .module).tag(Settings.NoiseBlanker.standard)
                Text(verbatim: "Wild").tag(Settings.NoiseBlanker.wild)
            }
            .modifier(ReceiverPickerStyle(stacked: stacked))
            .labelsHidden()
            .fixedSize()
            .help(Text("localSDR.receiver.noiseBlankerHelp", bundle: .module))
        } details: {
            switch model.receiver.noiseBlanker {
            case .off:
                EmptyView()
            case .standard:
                slider(String(localized: "localSDR.receiver.gate", bundle: .module), value: intBinding(\.gate), range: range(Settings.gateRange),
                       step: Double(Settings.gateStep), readout: "\(model.receiver.gate)")
                slider(String(localized: "localSDR.receiver.threshold", bundle: .module), value: intBinding(\.blankerThreshold),
                       range: range(Settings.blankerThresholdRange), step: 1, readout: "\(model.receiver.blankerThreshold)")
            case .wild:
                slider(String(localized: "localSDR.receiver.threshold", bundle: .module), value: bind(\.wildThreshold), range: Settings.wildThresholdRange,
                       step: Settings.wildThresholdStep,
                       readout: String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"), model.receiver.wildThreshold))
            }
        }
    }

    private var filterRow: some View {
        group {
            Text(verbatim: "NR").lineLimit(1).fixedSize().frame(minWidth: 34, alignment: .leading)
            Picker(String(localized: "localSDR.receiver.noiseFilter", bundle: .module), selection: Binding(
                get: { model.receiver.noiseFilter },
                set: { filter in model.updateReceiver { $0.select(noiseFilter: filter) } })) {
                Text("localSDR.receiver.off", bundle: .module).tag(Settings.NoiseFilter.off)
                Text(verbatim: "WDSP").tag(Settings.NoiseFilter.wdsp)
                Text(verbatim: "LMS").tag(Settings.NoiseFilter.lms)
                Text(verbatim: "Spectral").tag(Settings.NoiseFilter.spectral)
            }
            .modifier(ReceiverPickerStyle(stacked: stacked))
            .labelsHidden()
            .fixedSize()
            .help(Text("localSDR.receiver.noiseFilterHelp", bundle: .module))
        } details: {
            if model.receiver.noiseFilter.hasSeparateFilters {
                HStack(spacing: 14) {
                Toggle(String(localized: "localSDR.receiver.denoise", bundle: .module), isOn: bind(\.denoise))
                    .toggleStyle(.switch)
                    .fixedSize()
                Toggle(String(localized: "localSDR.receiver.autonotch", bundle: .module), isOn: bind(\.autonotch))
                    .toggleStyle(.switch)
                    .fixedSize()
                }
            }
        }
    }

    private func slider(_ title: String, value: Binding<Double>, range: ClosedRange<Double>,
                        step: Double, readout: String) -> some View {
        HStack(spacing: 6) {
            Text(verbatim: title).font(.caption).themedSecondaryForeground().fixedSize()
            Slider(value: value, in: range, step: step).frame(minWidth: 90, maxWidth: 220)
            Text(verbatim: readout).font(.caption.monospacedDigit()).frame(minWidth: 52, alignment: .leading)
        }
    }

    private func range(_ range: ClosedRange<Int>) -> ClosedRange<Double> {
        Double(range.lowerBound)...Double(range.upperBound)
    }

    private func bind<T: Equatable>(_ path: WritableKeyPath<KiwiReceiverSettings, T>) -> Binding<T> {
        Binding(get: { model.receiver[keyPath: path] },
                set: { value in model.updateReceiver { $0[keyPath: path] = value } })
    }

    private func intBinding(_ path: WritableKeyPath<KiwiReceiverSettings, Int>) -> Binding<Double> {
        Binding(get: { Double(model.receiver[keyPath: path]) },
                set: { value in model.updateReceiver { $0[keyPath: path] = Int(value.rounded()) } })
    }
}

/// Segmented in a row; a pop-up menu when stacked, since a segmented
/// control won't shrink below its natural width.
private struct ReceiverPickerStyle: ViewModifier {
    let stacked: Bool

    func body(content: Content) -> some View {
        if stacked {
            content.pickerStyle(.menu)
        } else {
            content.pickerStyle(.segmented)
        }
    }
}
