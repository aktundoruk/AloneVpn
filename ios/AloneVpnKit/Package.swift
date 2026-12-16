// swift-tools-version: 6.0
import PackageDescription

// What the iOS app and its packet tunnel extension share. Builds and tests
// without Xcode: `swift test --package-path ios/AloneVpnKit`.
let package = Package(
    name: "AloneVpnKit",
    platforms: [.iOS(.v16), .macOS(.v13)],
    products: [
        .library(name: "AloneVpnKit", targets: ["AloneVpnKit"]),
    ],
    targets: [
        .target(name: "AloneVpnKit"),
        .testTarget(name: "AloneVpnKitTests", dependencies: ["AloneVpnKit"]),
    ]
)
