/// Identifiers the app and its packet tunnel extension must agree on. They
/// also appear in `ios/Config/*.entitlements` and the Xcode project.
public enum AppIdentity {
    public static let appBundleId = "com.alonevpn.ios"
    public static let tunnelBundleId = "com.alonevpn.ios.tunnel"
    /// The App Group both processes share (profiles, logs).
    public static let appGroup = "group.com.alonevpn.ios"
}
