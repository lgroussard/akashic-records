package com.akashicrecords.data

import androidx.room.Entity
import androidx.room.PrimaryKey

// ---- What the sync did that every device should hear about (conflicts, items kept by edit-beats-delete). Synchronised
// like any table (entity type "SyncNotice"), read and written by sync.SyncNotices with plain SQL; same table in the
// desktop SchemaInitializer (AkashicRecords.Sync.SyncNotices.CreateSql).
@Entity(tableName = "SyncNotice")
data class SyncNoticeRow(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Kind: String,
    val EntityType: String,
    val EntitySyncId: String,
    val Label: String,
    val Field: String,
    val KeptValue: String?,
    val LostValue: String?,
    val KeptDevice: String,
    val LostDevice: String,
    val CreatedAt: String,
)
