import XCTest

final class Sts2DeviceUITests: XCTestCase {
    func testGameRemainsRunning() throws {
        let game = XCUIApplication(bundleIdentifier: "dev.sts2apple.game")
        game.launchArguments.append("--verbose")
        game.launch()

        XCTAssertTrue(
            game.wait(for: .runningForeground, timeout: 20),
            "The installed game did not reach the foreground."
        )

        // MainMenuEssentials and the heavier Common preload both complete
        // during this interval on the connected iPhone. Do not call
        // XCUIScreen.screenshot(): that API terminates this high-memory game
        // under the physical-device XCTest runner.
        sleep(25)

        XCTAssertEqual(game.state, .runningForeground)
    }
}
