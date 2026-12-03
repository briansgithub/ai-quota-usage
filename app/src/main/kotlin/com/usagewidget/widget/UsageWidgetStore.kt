package com.usagewidget.widget

import android.content.Context
import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.MutablePreferences
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.edit
import kotlinx.coroutines.flow.first
import java.io.File

/**
 * What the usage widget shows: the last snapshot, the next refresh time and the refresh spinner
 * (see [WidgetGlanceState]). One copy for every tile, since they all show the same data.
 */
object UsageWidgetStore {
    @Volatile private var store: DataStore<Preferences>? = null

    private fun of(context: Context): DataStore<Preferences> =
        store ?: synchronized(this) {
            store ?: PreferenceDataStoreFactory.create(
                produceFile = { File(context.applicationContext.filesDir, "datastore/usage_widget_state.preferences_pb") }
            ).also { store = it }
        }

    suspend fun read(context: Context): Preferences = of(context).data.first()

    suspend fun edit(context: Context, block: (MutablePreferences) -> Unit): Preferences =
        of(context).edit { block(it) }
}
