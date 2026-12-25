package com.usagewidget.refresh

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NotificationDismissSyncTest {
    @Test
    fun clearsOnlyWhenTheDismissIsAtLeastAsNewAsThePost() {
        assertTrue(NotificationDismissSync.shouldClear(1_000L, 1_000L))
        assertTrue(NotificationDismissSync.shouldClear(1_000L, 1_500L))
        assertFalse(NotificationDismissSync.shouldClear(2_000L, 1_500L))
        assertFalse(NotificationDismissSync.shouldClear(0L, 1_500L))
    }
}
