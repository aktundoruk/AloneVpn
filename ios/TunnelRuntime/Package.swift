// swift-tools-version: 6.3
import PackageDescription

// The OpenVPN engine for the app and its packet tunnel extension: Partout
// (GPL-3.0, https://github.com/partout-io/partout) pinned to a release, and
// that release's prebuilt native core (Zig/C with OpenSSL), checked by SwiftPM
// against the SHA-256 the release publishes. Change both together.
let package = Package(
    name: "TunnelRuntime",
    platforms: [.iOS(.v17), .macOS(.v13)],
    products: [
        .library(name: "TunnelRuntime", targets: ["TunnelRuntime"]),
    ],
    dependencies: [
        .package(url: "https://github.com/partout-io/partout", exact: "0.178.0"),
        .package(path: "../AloneVpnKit"),
    ],
    targets: [
        .target(
            name: "TunnelRuntime",
            dependencies: [
                .product(name: "PartoutRuntime", package: "partout"),
                .product(name: "AloneVpnKit", package: "AloneVpnKit"),
                "PartoutNative",
            ]
        ),
        .testTarget(name: "TunnelRuntimeTests", dependencies: ["TunnelRuntime"]),
        .binaryTarget(
            name: "PartoutNative",
            url: "https://github.com/partout-io/partout/releases/download/0.178.0/PartoutNative.xcframework.zip",
            checksum: "94765c6a4f5b09e518ad91b1dbbe7551126ba746456fb4dfef94fcccc6a479af"
        ),
    ],
    swiftLanguageModes: [.v6]
)
