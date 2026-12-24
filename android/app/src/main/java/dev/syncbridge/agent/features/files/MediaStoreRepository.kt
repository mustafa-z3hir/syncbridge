package dev.syncbridge.agent.features.files

import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.util.Size
import dev.syncbridge.agent.protocol.MediaFileItem
import dev.syncbridge.agent.protocol.ProtocolConstants
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap

data class MediaListPage(
    val total: Int,
    val items: List<MediaFileItem>,
)

data class FileMeta(
    val uri: Uri,
    val name: String,
    val size: Long,
)

class MediaStoreRepository(private val context: Context) {

    private val resolver = context.contentResolver

    private data class ActiveUpload(
        val id: String,
        val name: String,
        val mime: String,
        val pendingUri: Uri?,
        val legacyFile: File?,
        val output: OutputStream,
        val digest: MessageDigest,
    )

    private val activeUploads = ConcurrentHashMap<String, ActiveUpload>()

    fun listFiles(root: String, offset: Int, limit: Int): MediaListPage {
        val (collection, selection, selectionArgs) = collectionForRoot(root)
            ?: return MediaListPage(0, emptyList())

        val projection = arrayOf(
            MediaStore.MediaColumns._ID,
            MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.SIZE,
            MediaStore.MediaColumns.DATE_MODIFIED,
            MediaStore.MediaColumns.MIME_TYPE,
        )
        val sortOrder = "${MediaStore.MediaColumns.DATE_MODIFIED} DESC"

        val items = mutableListOf<MediaFileItem>()
        var total = 0

        resolver.query(collection, projection, selection, selectionArgs, sortOrder)?.use { cursor ->
            total = cursor.count
            if (offset < total && cursor.moveToPosition(offset)) {
                val idCol = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns._ID)
                val nameCol = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DISPLAY_NAME)
                val sizeCol = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.SIZE)
                val modCol = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DATE_MODIFIED)
                val mimeCol = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.MIME_TYPE)

                var count = 0
                do {
                    val id = cursor.getLong(idCol)
                    val name = cursor.getString(nameCol) ?: "file_$id"
                    val size = cursor.getLong(sizeCol)
                    val modifiedSec = cursor.getLong(modCol)
                    val mime = cursor.getString(mimeCol) ?: "application/octet-stream"
                    items.add(
                        MediaFileItem(
                            itemId = id,
                            name = name,
                            size = size,
                            modified = modifiedSec * 1000L,
                            mime = mime,
                        )
                    )
                    count++
                } while (count < limit && cursor.moveToNext())
            }
        }

        return MediaListPage(total = total, items = items)
    }

    fun loadThumbnailJpeg(root: String, itemId: Long): ByteArray? {
        val (collection, _, _) = collectionForRoot(root) ?: return null
        val uri = ContentUris.withAppendedId(collection, itemId)
        val bmp: Bitmap = try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                resolver.loadThumbnail(uri, Size(256, 256), null)
            } else {
                @Suppress("DEPRECATION")
                when (root) {
                    "images" -> MediaStore.Images.Thumbnails.getThumbnail(
                        resolver,
                        itemId,
                        MediaStore.Images.Thumbnails.MINI_KIND,
                        null,
                    )
                    "videos" -> MediaStore.Video.Thumbnails.getThumbnail(
                        resolver,
                        itemId,
                        MediaStore.Video.Thumbnails.MINI_KIND,
                        null,
                    )
                    else -> null
                }
            }
        } catch (_: Exception) {
            null
        } ?: return null

        return try {
            val out = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.JPEG, 75, out)
            out.toByteArray()
        } finally {
            bmp.recycle()
        }
    }

    fun getFileMeta(root: String, itemId: Long): FileMeta? {
        val (collection, _, _) = collectionForRoot(root) ?: return null
        val uri = ContentUris.withAppendedId(collection, itemId)
        val projection = arrayOf(
            MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.SIZE,
        )
        resolver.query(uri, projection, null, null, null)?.use { cursor ->
            if (cursor.moveToFirst()) {
                val name = cursor.getString(0) ?: "file_$itemId"
                val size = cursor.getLong(1)
                return FileMeta(uri = uri, name = name, size = size)
            }
        }
        return null
    }

    fun streamFile(
        meta: FileMeta,
        onChunk: (ByteArray, Int) -> Unit,
    ): String {
        val digest = MessageDigest.getInstance("SHA-256")
        val buffer = ByteArray(ProtocolConstants.FILE_CHUNK_SIZE)
        resolver.openInputStream(meta.uri)?.use { input ->
            while (true) {
                val read = input.read(buffer)
                if (read <= 0) break
                digest.update(buffer, 0, read)
                onChunk(buffer, read)
            }
        } ?: throw IllegalStateException("Cannot open input stream")

        return digest.digest().toHex()
    }

    fun beginUpload(id: String, name: String, mime: String): Pair<Boolean, String?> {
        val safeName = name.substringAfterLast('/').substringAfterLast('\\').ifBlank { "file.bin" }
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, safeName)
                    put(MediaStore.Downloads.MIME_TYPE, mime.ifBlank { "application/octet-stream" })
                    put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/SyncBridge")
                    put(MediaStore.Downloads.IS_PENDING, 1)
                }
                val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                    ?: return false to "insert_failed"
                val os = resolver.openOutputStream(uri) ?: run {
                    resolver.delete(uri, null, null)
                    return false to "open_stream_failed"
                }
                activeUploads[id] = ActiveUpload(
                    id = id,
                    name = safeName,
                    mime = mime,
                    pendingUri = uri,
                    legacyFile = null,
                    output = os,
                    digest = MessageDigest.getInstance("SHA-256"),
                )
                true to null
            } else {
                @Suppress("DEPRECATION")
                val dir = File(
                    Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS),
                    "SyncBridge",
                )
                if (!dir.exists()) dir.mkdirs()
                val target = File(dir, safeName)
                val os = FileOutputStream(target)
                activeUploads[id] = ActiveUpload(
                    id = id,
                    name = safeName,
                    mime = mime,
                    pendingUri = null,
                    legacyFile = target,
                    output = os,
                    digest = MessageDigest.getInstance("SHA-256"),
                )
                true to null
            }
        } catch (e: SecurityException) {
            false to "permission_denied"
        } catch (e: Exception) {
            false to (e.message ?: "io")
        }
    }

    fun writeUploadChunk(id: String, data: ByteArray) {
        val upload = activeUploads[id] ?: return
        try {
            upload.output.write(data)
            upload.digest.update(data)
        } catch (_: Exception) {
        }
    }

    fun finishUpload(id: String, expectedSha256: String): Pair<Boolean, String?> {
        val upload = activeUploads.remove(id) ?: return false to "not_found"
        return try {
            upload.output.flush()
            upload.output.close()
            val actualHex = upload.digest.digest().toHex()
            val matches = expectedSha256.isBlank() || actualHex.equals(expectedSha256.trim(), ignoreCase = true)
            if (!matches) {
                deletePartial(upload)
                return false to "sha256_mismatch"
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && upload.pendingUri != null) {
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.IS_PENDING, 0)
                }
                resolver.update(upload.pendingUri, values, null, null)
            }
            true to null
        } catch (e: Exception) {
            deletePartial(upload)
            false to (e.message ?: "io")
        }
    }

    fun cancelAllUploads() {
        val keys = activeUploads.keys.toList()
        for (k in keys) {
            activeUploads.remove(k)?.let { upload ->
                try {
                    upload.output.close()
                } catch (_: Exception) {
                }
                deletePartial(upload)
            }
        }
    }

    private fun deletePartial(upload: ActiveUpload) {
        try {
            if (upload.pendingUri != null) {
                resolver.delete(upload.pendingUri, null, null)
            }
            upload.legacyFile?.delete()
        } catch (_: Exception) {
        }
    }

    private data class CollectionQuery(
        val uri: Uri,
        val selection: String?,
        val selectionArgs: Array<String>?,
    )

    private fun collectionForRoot(root: String): CollectionQuery? {
        return when (root.lowercase()) {
            "images" -> CollectionQuery(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, null, null)
            "videos" -> CollectionQuery(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, null, null)
            "audio" -> CollectionQuery(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, null, null)
            "downloads" -> {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    CollectionQuery(MediaStore.Downloads.EXTERNAL_CONTENT_URI, null, null)
                } else {
                    @Suppress("DEPRECATION")
                    CollectionQuery(
                        MediaStore.Files.getContentUri("external"),
                        "${MediaStore.MediaColumns.DATA} LIKE ?",
                        arrayOf("%/Download/%"),
                    )
                }
            }
            else -> null
        }
    }

    private fun ByteArray.toHex(): String = buildString(size * 2) {
        for (b in this@toHex) {
            val v = b.toInt() and 0xFF
            append(Character.forDigit(v ushr 4, 16))
            append(Character.forDigit(v and 0x0F, 16))
        }
    }
}
