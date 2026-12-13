import XCTest
@testable import OpenBoard

final class BoardDropLayoutTests: XCTestCase {
    @MainActor func testMatchesOriginalUniformLayoutWithoutPlaceholder() async {
        var layout = BoardDropLayout()
        layout.update((0..<100).map(String.init))
        let frames = Dictionary(uniqueKeysWithValues: (0..<100).map {
            (String($0), CGRect(x: 0, y: $0 * 72, width: 240, height: 64))
        })
        for y in stride(from: -10, through: 7250, by: 3) {
            // Frozen reference: the original 64 pt cards plus 8 pt spacing.
            let reference = (0..<100).first { Double(y) < Double($0 * 72 + 32) } ?? 100
            XCTAssertEqual(layout.slot(at: CGFloat(y), excluding: "other", frames: frames,
                                       viewport: CGRect(x: 0, y: 0, width: 240, height: 7300)), reference)
        }
    }

    @MainActor func testLazyLaneUsesRealIndicesAndVariableHeights() async {
        var layout = BoardDropLayout()
        layout.update((0..<1000).map(String.init))
        let viewport = CGRect(x: 0, y: 100, width: 240, height: 400)
        let frames = [
            "500": CGRect(x: 0, y: 80, width: 240, height: 120),
            "501": CGRect(x: 0, y: 208, width: 240, height: 52),
            "502": CGRect(x: 0, y: 268, width: 240, height: 190),
            // A stale offscreen measurement cannot change the answer.
            "2": CGRect(x: 0, y: -200, width: 240, height: 100),
        ]
        XCTAssertEqual(layout.slot(at: 110, excluding: "0", frames: frames, viewport: viewport), 499)
        XCTAssertEqual(layout.slot(at: 240, excluding: "0", frames: frames, viewport: viewport), 501)
        XCTAssertEqual(layout.slot(at: 490, excluding: "0", frames: frames, viewport: viewport), 502)
    }

    @MainActor func testInlineCreationOffsetAndUnmeasuredLane() async {
        var layout = BoardDropLayout()
        layout.update(["a", "b"])
        let viewport = CGRect(x: 0, y: 0, width: 240, height: 500)
        let frames = ["a": CGRect(x: 0, y: 120, width: 240, height: 80),
                      "b": CGRect(x: 0, y: 208, width: 240, height: 80)]
        XCTAssertEqual(layout.slot(at: 150, excluding: "other", frames: frames, viewport: viewport), 0)
        XCTAssertNil(layout.slot(at: 150, excluding: "other", frames: [:], viewport: viewport))
        layout.update(["a"])
        XCTAssertEqual(layout.slot(at: 150, excluding: "a", frames: [:], viewport: viewport), 0)
    }

    @MainActor func testOrderChangesDiscardOldIndices() async {
        var layout = BoardDropLayout()
        layout.update(["a", "b", "c"])
        layout.update(["c", "a"])
        let frame = CGRect(x: 0, y: 0, width: 240, height: 100)
        XCTAssertEqual(layout.slot(at: 20, excluding: "other", frames: ["c": frame], viewport: frame), 0)
        XCTAssertNil(layout.slot(at: 20, excluding: "other", frames: ["b": frame], viewport: frame))
    }

    @MainActor func testEdgeSpeedIsSymmetricAndBounded() async {
        XCTAssertEqual(BoardDrag.edgeSpeed(300, lower: 0, upper: 600), 0)
        XCTAssertEqual(BoardDrag.edgeSpeed(32, lower: 0, upper: 600), -450)
        XCTAssertEqual(BoardDrag.edgeSpeed(568, lower: 0, upper: 600), 450)
        XCTAssertEqual(BoardDrag.edgeSpeed(-100, lower: 0, upper: 600), -900)
        XCTAssertEqual(BoardDrag.edgeSpeed(700, lower: 0, upper: 600), 900)
        XCTAssertEqual(BoardDrag.edgeSpeed(0, lower: 0, upper: 0), 0)
    }
    @MainActor func testOutgoingCardCannotEraseOrReplaceDestinationGeometry() async {
        let geometry = BoardGeometry()
        let source = UUID(), destination = UUID()
        let old = CGRect(x: 0, y: 0, width: 240, height: 80)
        let new = CGRect(x: 260, y: 100, width: 240, height: 80)
        geometry.measureCard("task", owner: source, frame: old)
        geometry.measureCard("task", owner: destination, frame: new)
        geometry.measureCard("task", owner: source, frame: old.offsetBy(dx: 0, dy: 10))
        XCTAssertEqual(geometry.cards["task"], new)
        geometry.removeCard("task", owner: source)
        XCTAssertEqual(geometry.cards["task"], new)
        geometry.removeCard("task", owner: destination)
        XCTAssertNil(geometry.cards["task"])
    }

    @MainActor func testContentTranslationPreservesLayoutAndDestinationOwnership() async {
        let geometry = BoardGeometry()
        let source = UUID(), destination = UUID()
        let local = CGRect(x: 0, y: 180, width: 240, height: 80)
        geometry.measureContentOrigin(CGPoint(x: 20, y: 100), laneID: "source")
        geometry.measureCard("task", owner: source, frame: local, laneID: "source")
        XCTAssertEqual(geometry.cards["task"], local.offsetBy(dx: 20, dy: 100))
        // Scroll and horizontal board movement change only the lane translation.
        geometry.measureContentOrigin(CGPoint(x: -30, y: -250), laneID: "source")
        XCTAssertEqual(geometry.cards["task"], local.offsetBy(dx: -30, dy: -250))
        geometry.measureContentOrigin(CGPoint(x: 270, y: 80), laneID: "destination")
        geometry.measureCard("task", owner: destination, frame: local, laneID: "destination")
        geometry.measureContentOrigin(CGPoint(x: -30, y: -500), laneID: "source")
        XCTAssertEqual(geometry.cards["task"], local.offsetBy(dx: 270, dy: 80))
        geometry.removeCard("task", owner: source)
        XCTAssertEqual(geometry.cards["task"], local.offsetBy(dx: 270, dy: 80))
        geometry.measureContentOrigin(CGPoint(x: 270, y: -40), laneID: "destination")
        XCTAssertEqual(geometry.cards["task"], local.offsetBy(dx: 270, dy: -40))
    }

    @MainActor func testReturningToLastSlotSurvivesOutgoingPlaceholderCallbacks() async {
        let geometry = BoardGeometry()
        let outgoing = UUID(), returning = UUID()
        let old = CGRect(x: 0, y: 300, width: 240, height: 80)
        let new = old.offsetBy(dx: 0, dy: -80)
        // Same lane AND slot, but two view lifetimes during an animated round trip.
        geometry.registerPlaceholder(laneID: "source", slot: 3, owner: outgoing)
        geometry.measurePlaceholder(old, laneID: "source", slot: 3, owner: outgoing)
        geometry.registerPlaceholder(laneID: "source", slot: 3, owner: returning)
        geometry.measurePlaceholder(new, laneID: "source", slot: 3, owner: returning)
        geometry.measurePlaceholder(old, laneID: "source", slot: 3, owner: outgoing)
        XCTAssertEqual(geometry.placeholders["source"]?.frame, new)
        geometry.removePlaceholder(laneID: "source", owner: outgoing)
        XCTAssertEqual(geometry.placeholders["source"]?.frame, new)
        XCTAssertEqual(geometry.placeholders["source"]?.slot, 3)
        geometry.removePlaceholder(laneID: "source", owner: returning)
        XCTAssertNil(geometry.placeholders["source"])
    }

    @MainActor func testPlaceholderOwnersClearTogether() async {
        let geometry = BoardGeometry()
        let first = UUID(), second = UUID()
        let frame = CGRect(x: 0, y: 0, width: 240, height: 80)
        geometry.registerPlaceholder(laneID: "source", slot: 0, owner: first)
        geometry.measurePlaceholder(frame, laneID: "source", slot: 0, owner: first)
        geometry.registerPlaceholder(laneID: "source", slot: 0, owner: second)
        geometry.measurePlaceholder(frame, laneID: "source", slot: 0, owner: second)
        geometry.removePlaceholder(laneID: "source", owner: first)
        XCTAssertNotNil(geometry.placeholders["source"])
        geometry.clearPlaceholders()
        geometry.removePlaceholder(laneID: "source", owner: second)
        XCTAssertTrue(geometry.placeholders.isEmpty)
    }


    @MainActor func testRemovedOwnerCannotReviveWithLateMeasurement() async {
        let geometry = BoardGeometry()
        let old = UUID(), new = UUID()
        let frame = CGRect(x: 10, y: 20, width: 240, height: 80)
        geometry.registerPlaceholder(laneID: "lane", slot: 0, owner: old)
        geometry.measurePlaceholder(frame, laneID: "lane", slot: 0, owner: old)
        geometry.removePlaceholder(laneID: "lane", owner: old)
        geometry.registerPlaceholder(laneID: "lane", slot: 0, owner: new)
        geometry.measurePlaceholder(frame, laneID: "lane", slot: 0, owner: new)
        XCTAssertFalse(geometry.measurePlaceholder(frame.offsetBy(dx: 100, dy: 100), laneID: "lane", slot: 0, owner: old))
        XCTAssertEqual(geometry.placeholders["lane"]?.frame, frame)
        geometry.clearPlaceholders()
        XCTAssertFalse(geometry.measurePlaceholder(frame, laneID: "lane", slot: 0, owner: new))
    }

    @MainActor func testInvalidOrWrongSlotFramesCannotStartLanding() async {
        let geometry = BoardGeometry(), owner = UUID()
        geometry.registerPlaceholder(laneID: "lane", slot: 1, owner: owner)
        for frame in [CGRect.zero, CGRect(x: 0, y: 0, width: 240, height: 1),
                      CGRect(x: CGFloat.infinity, y: 0, width: 240, height: 80)] {
            XCTAssertFalse(geometry.measurePlaceholder(frame, laneID: "lane", slot: 1, owner: owner))
        }
        XCTAssertFalse(geometry.measurePlaceholder(CGRect(x: 0, y: 0, width: 240, height: 80), laneID: "lane", slot: 0, owner: owner))
        XCTAssertNil(geometry.placeholders["lane"])
    }
}
