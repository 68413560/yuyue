// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "TranscribeCpp",
    platforms: [.macOS(.v14), .iOS(.v17)],
    products: [
        .library(name: "CTranscribe", targets: ["CTranscribe"]),
    ],
    targets: [
        .binaryTarget(
            name: "CTranscribe",
            path: "TranscribeCpp.xcframework"
        ),
    ]
)
