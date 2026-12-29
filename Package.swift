// swift-tools-version: 6.0
import PackageDescription
import Foundation

let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
let generated = ["engine/__pycache__", "macOS/__pycache__", "build", "mesh-source", "out"].filter {
    FileManager.default.fileExists(atPath: root.appendingPathComponent($0).path)
}

// Open this package in Xcode to work on the native client. The independent
// macOS/build.sh path also assembles the signed .app and optional examples.
let package = Package(
    name: "EONStudio",
    platforms: [.macOS(.v14)],
    products: [.executable(name: "EONStudio", targets: ["EONStudio"])],
    targets: [
        .executableTarget(
            name: "EONStudio",
            path: ".",
            exclude: [
                "CMakeLists.txt", "README.md", "docs", "examples", "native", "packaging",
                "tests", "windows", "workbench", "macOS/Tests", "macOS/PackageTests",
                "macOS/Icon.swift", "macOS/Info.plist", "macOS/build.sh", "macOS/swift-package.sh",
                "engine/Cardio", "macOS/build-cardio.sh", "macOS/build-suite.sh", "macOS/assemble-engine.sh",
                "macOS/stage-cardio.py", "macOS/stage-suite.py", "macOS/stage-solver.py",
                "macOS/vascular", "macOS/prepare-cardio.py", "macOS/prepare-suite.py", "macOS/README.md",
                "macOS/USABILITY.md", "macOS/package.sh", "macOS/verify-port.sh"
            ] + generated,
            sources: ["macOS/Sources"],
            resources: [.copy("engine/SuiteWorker.py"), .copy("macOS/launch.py"), .copy("macOS/PORTING.md")]
        ),
        .testTarget(name: "EONStudioTests", dependencies: ["EONStudio"], path: "macOS/PackageTests")
    ],
    swiftLanguageModes: [.v6]
)
