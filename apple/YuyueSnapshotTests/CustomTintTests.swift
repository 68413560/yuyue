import SwiftUI
import XCTest
@testable import Yuyue

final class CustomTintTests: XCTestCase {
    @MainActor
    func testResolvePresetsAndFallbacks() {
        XCTAssertEqual(YYTint.resolve("camel").id, "camel")
        XCTAssertFalse(YYTint.resolve("camel").isCustom)
        XCTAssertNil(YYTint.resolve("camel").readerStyle)
        XCTAssertEqual(YYTint.resolve("sage").id, "sage")
        XCTAssertEqual(YYTint.resolve("mist").id, "mist")
        XCTAssertEqual(YYTint.resolve("blush").id, "blush")
        XCTAssertEqual(YYTint.resolve("winblue").id, "camel")
        XCTAssertEqual(YYTint.resolve("unknown").id, "camel")
        XCTAssertEqual(YYTint.resolve(nil).id, "camel")
    }

    @MainActor
    func testResolveCustomHexAndButtonPalette() throws {
        let custom = YYTint.resolve("#2563eb")
        XCTAssertEqual(custom.id, "#2563EB")
        XCTAssertTrue(custom.isCustom)
        XCTAssertEqual(custom.readerTintID, "custom")
        let style = try XCTUnwrap(custom.readerStyle)
        XCTAssertTrue(style.contains("--yy-tc-accent-l:#2563EB"))
        XCTAssertTrue(style.contains("--yy-tc-mk-line-d:"))

        let lightBtn = YYButtonPalette.resolve(tint: custom, scheme: .light)
        let darkBtn = YYButtonPalette.resolve(tint: custom, scheme: .dark)
        XCTAssertEqual(lightBtn.mainBorderWidth, 1.0)
        XCTAssertEqual(darkBtn.mainBorderWidth, 1.0)

        let extreme = YYTint.resolve("#FFFF00")
        XCTAssertEqual(extreme.id, "#FFFF00")
        XCTAssertTrue(extreme.isCustom)
        XCTAssertNotEqual(YYTint.palette(for: "#FFFF00").light.accent, "#FFFF00")
    }
}
