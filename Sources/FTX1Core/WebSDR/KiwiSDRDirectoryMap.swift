import MapKit
import SwiftUI
#if os(macOS)
import AppKit
private typealias MapRepresentable = NSViewRepresentable
private typealias MapEdgeInsets = NSEdgeInsets

private func mapSymbol(_ name: String) -> NSImage? {
    NSImage(systemSymbolName: name, accessibilityDescription: nil)
}
#else
import UIKit
private typealias MapRepresentable = UIViewRepresentable
private typealias MapEdgeInsets = UIEdgeInsets

private func mapSymbol(_ name: String) -> UIImage? {
    UIImage(systemName: name)
}
#endif

/// The Stations sheet's KiwiSDR list on a map (the sheet's List/Map
/// switch): the same search and filter results, a pin per station with a
/// position — green with a free channel, red when full, a star glyph for a
/// favorite — and the operator's grid square as a home pin. Nearby pins
/// group into counts (`MKMapView` clustering; SwiftUI's `Map` can't, and
/// ~900 separate pins are cluttered); clicking a group zooms in. Clicking a
/// pin selects the station, the same selection the table uses, so the
/// sheet's Use Station and the card under the map work on it. Follows
/// OutpostSDR's directory map.
struct KiwiSDRDirectoryMap: MapRepresentable {
    var stations: [KiwiSDRStation]
    var favoriteIDs: Set<String>
    @Binding var selection: KiwiSDRStation.ID?
    /// When this changes (a new search or filter), the map zooms to fit
    /// what's left.
    var fitKey: String
    var home: (latitude: Double, longitude: Double)?

    func makeCoordinator() -> Coordinator { Coordinator(selection: $selection) }

    #if os(macOS)
    func makeNSView(context: Context) -> MKMapView { makeMap(context) }
    func updateNSView(_ map: MKMapView, context: Context) { update(map, context) }
    #else
    func makeUIView(context: Context) -> MKMapView { makeMap(context) }
    func updateUIView(_ map: MKMapView, context: Context) { update(map, context) }
    #endif

    private func makeMap(_ context: Context) -> MKMapView {
        let map = MKMapView()
        map.delegate = context.coordinator
        map.pointOfInterestFilter = .excludingAll
        map.showsCompass = true
        #if os(macOS)
        map.showsZoomControls = true
        #endif
        map.register(KiwiStationMarkerView.self,
                     forAnnotationViewWithReuseIdentifier: KiwiStationMarkerView.reuseID)
        map.register(KiwiStationClusterView.self,
                     forAnnotationViewWithReuseIdentifier: MKMapViewDefaultClusterAnnotationViewReuseIdentifier)
        map.register(MKMarkerAnnotationView.self,
                     forAnnotationViewWithReuseIdentifier: Coordinator.homeReuseID)
        return map
    }

    private func update(_ map: MKMapView, _ context: Context) {
        let c = context.coordinator
        c.selection = $selection
        c.favoriteIDs = favoriteIDs
        c.syncHome(map, home: home)
        c.sync(map, with: stations.filter { $0.latitude != nil && $0.longitude != nil })
        if c.fittedKey != fitKey {
            c.fittedKey = fitKey
            c.fit(map)
        }
        c.select(selection, in: map)
    }

    @MainActor
    final class Coordinator: NSObject, MKMapViewDelegate {
        static let homeReuseID = "home"

        var selection: Binding<KiwiSDRStation.ID?>
        var fittedKey: String?
        var favoriteIDs: Set<String> = []
        private var pins: [String: KiwiStationAnnotation] = [:]
        private var homePin: MKPointAnnotation?

        init(selection: Binding<KiwiSDRStation.ID?>) { self.selection = selection }

        /// Adds, removes and updates pins to match `stations`, keeping the
        /// ones still there so the map doesn't flicker on a refresh.
        func sync(_ map: MKMapView, with stations: [KiwiSDRStation]) {
            let wanted = Dictionary(stations.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
            let gone = pins.keys.filter { wanted[$0] == nil }
            map.removeAnnotations(gone.compactMap { pins.removeValue(forKey: $0) })
            var added: [KiwiStationAnnotation] = []
            for (id, station) in wanted {
                let favorite = favoriteIDs.contains(WebSDRFavorite.key(station.hostPort))
                if let pin = pins[id] {
                    guard pin.station != station || pin.isFavorite != favorite else { continue }
                    if pin.station.latitude != station.latitude || pin.station.longitude != station.longitude {
                        map.removeAnnotation(pin)
                        let fresh = KiwiStationAnnotation(station, isFavorite: favorite)
                        pins[id] = fresh
                        added.append(fresh)
                    } else {
                        pin.station = station
                        pin.isFavorite = favorite
                        (map.view(for: pin) as? KiwiStationMarkerView)?.configure(for: pin)
                    }
                } else {
                    let pin = KiwiStationAnnotation(station, isFavorite: favorite)
                    pins[id] = pin
                    added.append(pin)
                }
            }
            map.addAnnotations(added)
        }

        func syncHome(_ map: MKMapView, home: (latitude: Double, longitude: Double)?) {
            let coordinate = home.map { CLLocationCoordinate2D(latitude: $0.latitude, longitude: $0.longitude) }
            if let homePin, coordinate.map({ $0.latitude == homePin.coordinate.latitude
                && $0.longitude == homePin.coordinate.longitude }) == true {
                return
            }
            if let homePin { map.removeAnnotation(homePin) }
            homePin = nil
            guard let coordinate else { return }
            let pin = MKPointAnnotation()
            pin.coordinate = coordinate
            pin.title = String(localized: "kiwiSDRDirectory.mapHome", bundle: .module)
            homePin = pin
            map.addAnnotation(pin)
        }

        func fit(_ map: MKMapView) {
            let all = Array(pins.values)
            guard !all.isEmpty else { return }
            if all.count == 1 {
                map.setRegion(MKCoordinateRegion(center: all[0].coordinate,
                                                 latitudinalMeters: 400_000, longitudinalMeters: 400_000),
                              animated: true)
            } else {
                let rect = all.reduce(MKMapRect.null) { r, pin in
                    r.union(MKMapRect(origin: MKMapPoint(pin.coordinate), size: MKMapSize(width: 1, height: 1)))
                }
                map.setVisibleMapRect(rect, edgePadding: MapEdgeInsets(top: 40, left: 40, bottom: 40, right: 40),
                                      animated: true)
            }
        }

        func select(_ id: KiwiSDRStation.ID?, in map: MKMapView) {
            let current = map.selectedAnnotations.compactMap { $0 as? KiwiStationAnnotation }.first?.station.id
            guard current != id else { return }
            if let id, let pin = pins[id] {
                map.selectAnnotation(pin, animated: true)
            } else {
                map.selectedAnnotations.forEach { map.deselectAnnotation($0, animated: true) }
            }
        }

        func mapView(_ map: MKMapView, viewFor annotation: any MKAnnotation) -> MKAnnotationView? {
            if let pin = annotation as? KiwiStationAnnotation {
                let view = map.dequeueReusableAnnotationView(withIdentifier: KiwiStationMarkerView.reuseID, for: pin)
                (view as? KiwiStationMarkerView)?.configure(for: pin)
                return view
            }
            if annotation === homePin {
                let view = map.dequeueReusableAnnotationView(withIdentifier: Self.homeReuseID, for: annotation)
                if let marker = view as? MKMarkerAnnotationView {
                    marker.markerTintColor = .systemBlue
                    marker.glyphImage = mapSymbol("house.fill")
                    marker.displayPriority = .required
                    marker.titleVisibility = .visible
                }
                return view
            }
            return nil
        }

        func mapView(_ map: MKMapView, didSelect view: MKAnnotationView) {
            guard let annotation = view.annotation else { return }
            if let cluster = annotation as? MKClusterAnnotation {
                // A group: zoom in on it rather than select it.
                map.deselectAnnotation(cluster, animated: false)
                map.showAnnotations(cluster.memberAnnotations, animated: true)
            } else if let pin = annotation as? KiwiStationAnnotation, selection.wrappedValue != pin.station.id {
                selection.wrappedValue = pin.station.id
            }
        }

        func mapView(_ map: MKMapView, didDeselect view: MKAnnotationView) {
            if let pin = view.annotation as? KiwiStationAnnotation, selection.wrappedValue == pin.station.id {
                selection.wrappedValue = nil
            }
        }
    }
}

/// Used only on the main actor, like the map that holds it.
final class KiwiStationAnnotation: NSObject, MKAnnotation {
    var station: KiwiSDRStation
    var isFavorite: Bool
    let coordinate: CLLocationCoordinate2D

    init(_ station: KiwiSDRStation, isFavorite: Bool) {
        self.station = station
        self.isFavorite = isFavorite
        coordinate = CLLocationCoordinate2D(latitude: station.latitude ?? 0, longitude: station.longitude ?? 0)
    }

    var title: String? { station.name }
}

/// Green with a free channel, red when full (the table's Users colour),
/// grey when the listing gives no channel count; a star glyph for a
/// favorite.
final class KiwiStationMarkerView: MKMarkerAnnotationView {
    static let reuseID = "kiwi"

    override init(annotation: (any MKAnnotation)?, reuseIdentifier: String?) {
        super.init(annotation: annotation, reuseIdentifier: reuseIdentifier)
        clusteringIdentifier = "kiwi"
        titleVisibility = .adaptive
        subtitleVisibility = .hidden
        displayPriority = .defaultHigh
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override func prepareForDisplay() {
        super.prepareForDisplay()
        if let pin = annotation as? KiwiStationAnnotation { configure(for: pin) }
    }

    func configure(for pin: KiwiStationAnnotation) {
        let station = pin.station
        markerTintColor = station.usersMax == 0 ? .systemGray : (station.isFull ? .systemRed : .systemGreen)
        glyphImage = mapSymbol(pin.isFavorite ? "star.fill" : "antenna.radiowaves.left.and.right")
        displayPriority = pin.isFavorite ? .required : .defaultHigh
        #if os(macOS)
        setAccessibilityLabel(station.name)
        #else
        accessibilityLabel = station.name
        #endif
    }
}

/// A count of nearby stations; green if any of them has a free channel.
final class KiwiStationClusterView: MKMarkerAnnotationView {
    override init(annotation: (any MKAnnotation)?, reuseIdentifier: String?) {
        super.init(annotation: annotation, reuseIdentifier: reuseIdentifier)
        displayPriority = .required
        titleVisibility = .hidden
        subtitleVisibility = .hidden
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    /// MapKit reuses the cluster annotation as members come and go, so
    /// read it each time it's shown.
    override func prepareForDisplay() {
        super.prepareForDisplay()
        guard let cluster = annotation as? MKClusterAnnotation else { return }
        let members = cluster.memberAnnotations.compactMap { $0 as? KiwiStationAnnotation }
        glyphText = "\(members.count)"
        markerTintColor = members.contains { !$0.station.isFull && $0.station.usersMax > 0 }
            ? .systemGreen : .systemRed
    }
}
