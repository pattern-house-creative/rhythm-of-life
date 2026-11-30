package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class QuickCaptureWindowTest {
    @get:Rule val rule = createAndroidComposeRule<QuickCaptureActivity>()

    @Test fun composerUsesOnlyItsFloatingActivityWindow() {
        rule.onNodeWithTag("capture-panel").assertIsDisplayed()
        // A second dialog window can shift the underlying app's scroll position as the IME closes.
        rule.onAllNodes(isDialog()).assertCountEquals(0)
        assertTrue(rule.activity.window.isFloating)
    }
}
