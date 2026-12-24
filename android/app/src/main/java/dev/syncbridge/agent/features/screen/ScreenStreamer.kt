package dev.syncbridge.agent.features.screen

import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.util.DisplayMetrics
import android.view.WindowManager
import dev.syncbridge.agent.protocol.BinaryFrames
import dev.syncbridge.agent.protocol.ScreenStatus
import java.io.ByteArrayOutputStream
import kotlin.math.roundToInt

class ScreenStreamer(
    private val context: Context,
    private val onFrameReady: (ByteArray) -> Unit,
    private val canSendFrame: () -> Boolean,
    private val onStateChanged: (ScreenStatus) -> Unit,
) {
    private val appContext = context.applicationContext
    private val projectionManager =
        appContext.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
    private val displayManager =
        appContext.getSystemService(Context.DISPLAY_SERVICE) as DisplayManager

    private var handlerThread: HandlerThread? = null
    private var handler: Handler? = null

    private var mediaProjection: MediaProjection? = null
    private var virtualDisplay: VirtualDisplay? = null
    private var imageReader: ImageReader? = null
    private var displayListener: DisplayManager.DisplayListener? = null

    @Volatile
    private var maxSize: Int = 1280
    @Volatile
    private var fps: Int = 12
    @Volatile
    private var quality: Int = 60

    @Volatile
    private var currentWidth: Int = 0
    @Volatile
    private var currentHeight: Int = 0
    @Volatile
    private var lastFrameSentMs: Long = 0L

    private var reusableBitmap: Bitmap? = null

    private val projectionCallback = object : MediaProjection.Callback() {
        override fun onStop() {
            stopInternal(reportIdle = true)
        }
    }

    fun isActive(): Boolean = mediaProjection != null

    fun currentStatus(): ScreenStatus {
        return if (mediaProjection != null) {
            ScreenStatus("streaming", currentWidth, currentHeight)
        } else {
            ScreenStatus("idle", 0, 0)
        }
    }

    fun updateConfig(maxSize: Int, fps: Int, quality: Int) {
        val prevMax = this.maxSize
        this.maxSize = maxSize.coerceIn(240, 4096)
        this.fps = fps.coerceIn(1, 60)
        this.quality = quality.coerceIn(10, 100)
        if (prevMax != this.maxSize && mediaProjection != null) {
            handler?.post { reconfigureSurface() }
        }
    }

    fun start(resultCode: Int, data: Intent, maxSize: Int, fps: Int, quality: Int) {
        stopInternal(reportIdle = false)

        this.maxSize = maxSize.coerceIn(240, 4096)
        this.fps = fps.coerceIn(1, 60)
        this.quality = quality.coerceIn(10, 100)

        val thread = HandlerThread("SyncBridgeScreen").apply { start() }
        val h = Handler(thread.looper)
        handlerThread = thread
        handler = h

        val projection = try {
            projectionManager.getMediaProjection(resultCode, data)
        } catch (_: Exception) {
            null
        }
        if (projection == null) {
            onStateChanged(ScreenStatus("error", 0, 0))
            stopInternal(reportIdle = false)
            return
        }

        mediaProjection = projection
        // Android 14+ requires registering callback BEFORE createVirtualDisplay
        projection.registerCallback(projectionCallback, h)

        val (w, hPx, dpi) = computeScaledMetrics()
        currentWidth = w
        currentHeight = hPx

        val reader = ImageReader.newInstance(w, hPx, PixelFormat.RGBA_8888, 2)
        reader.setOnImageAvailableListener({ r -> processLatestImage(r) }, h)
        imageReader = reader

        virtualDisplay = projection.createVirtualDisplay(
            "SyncBridgeScreen",
            w,
            hPx,
            dpi,
            DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
            reader.surface,
            null,
            h,
        )

        val dl = object : DisplayManager.DisplayListener {
            override fun onDisplayAdded(displayId: Int) {}
            override fun onDisplayRemoved(displayId: Int) {}
            override fun onDisplayChanged(displayId: Int) {
                if (displayId == android.view.Display.DEFAULT_DISPLAY) {
                    handler?.post { reconfigureSurface() }
                }
            }
        }
        displayListener = dl
        displayManager.registerDisplayListener(dl, h)

        onStateChanged(ScreenStatus("streaming", w, hPx))
    }

    fun stop() {
        stopInternal(reportIdle = true)
    }

    private fun reconfigureSurface() {
        val vd = virtualDisplay ?: return
        val (w, hPx, dpi) = computeScaledMetrics()
        if (w == currentWidth && hPx == currentHeight) return

        currentWidth = w
        currentHeight = hPx

        val oldReader = imageReader
        val newReader = ImageReader.newInstance(w, hPx, PixelFormat.RGBA_8888, 2)
        newReader.setOnImageAvailableListener({ r -> processLatestImage(r) }, handler)
        imageReader = newReader

        vd.resize(w, hPx, dpi)
        vd.surface = newReader.surface
        oldReader?.close()

        reusableBitmap?.recycle()
        reusableBitmap = null

        onStateChanged(ScreenStatus("streaming", w, hPx))
    }

    private fun processLatestImage(reader: ImageReader) {
        val image = try {
            reader.acquireLatestImage()
        } catch (_: Exception) {
            null
        } ?: return

        try {
            val now = System.currentTimeMillis()
            val minInterval = 1000L / fps.coerceAtLeast(1)
            if (now - lastFrameSentMs < minInterval) return
            if (!canSendFrame()) return

            val plane = image.planes[0]
            val buffer = plane.buffer
            val pixelStride = plane.pixelStride
            val rowStride = plane.rowStride
            val rowPadding = rowStride - pixelStride * image.width
            val bitmapWidth = image.width + rowPadding / pixelStride

            var bmp = reusableBitmap
            if (bmp == null || bmp.width != bitmapWidth || bmp.height != image.height) {
                bmp?.recycle()
                bmp = Bitmap.createBitmap(bitmapWidth, image.height, Bitmap.Config.ARGB_8888)
                reusableBitmap = bmp
            }
            bmp.copyPixelsFromBuffer(buffer)

            val cropped = if (bitmapWidth != image.width) {
                Bitmap.createBitmap(bmp, 0, 0, image.width, image.height)
            } else {
                bmp
            }

            val baos = ByteArrayOutputStream()
            cropped.compress(Bitmap.CompressFormat.JPEG, quality, baos)
            if (cropped !== bmp) {
                cropped.recycle()
            }

            val frameBytes = BinaryFrames.encodeScreenFrame(baos.toByteArray())
            lastFrameSentMs = now
            onFrameReady(frameBytes)
        } catch (_: Exception) {
        } finally {
            image.close()
        }
    }

    private fun computeScaledMetrics(): Triple<Int, Int, Int> {
        val wm = appContext.getSystemService(Context.WINDOW_SERVICE) as WindowManager
        val rawW: Int
        val rawH: Int
        val dpi: Int
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bounds = wm.currentWindowMetrics.bounds
            rawW = bounds.width().coerceAtLeast(1)
            rawH = bounds.height().coerceAtLeast(1)
            dpi = appContext.resources.configuration.densityDpi
        } else {
            val dm = DisplayMetrics()
            @Suppress("DEPRECATION")
            wm.defaultDisplay.getRealMetrics(dm)
            rawW = dm.widthPixels.coerceAtLeast(1)
            rawH = dm.heightPixels.coerceAtLeast(1)
            dpi = dm.densityDpi
        }

        val longest = maxOf(rawW, rawH)
        val scale = if (longest > maxSize) maxSize.toFloat() / longest.toFloat() else 1f
        // Ensure even dimensions for hardware/encoder friendliness
        val w = ((rawW * scale).roundToInt().coerceAtLeast(2)) and 1.inv()
        val h = ((rawH * scale).roundToInt().coerceAtLeast(2)) and 1.inv()
        return Triple(w, h, dpi)
    }

    private fun stopInternal(reportIdle: Boolean) {
        displayListener?.let {
            try {
                displayManager.unregisterDisplayListener(it)
            } catch (_: Exception) {
            }
        }
        displayListener = null

        try {
            virtualDisplay?.release()
        } catch (_: Exception) {
        }
        virtualDisplay = null

        try {
            imageReader?.close()
        } catch (_: Exception) {
        }
        imageReader = null

        reusableBitmap?.recycle()
        reusableBitmap = null

        val proj = mediaProjection
        mediaProjection = null
        if (proj != null) {
            try {
                proj.unregisterCallback(projectionCallback)
            } catch (_: Exception) {
            }
            try {
                proj.stop()
            } catch (_: Exception) {
            }
        }

        handlerThread?.quitSafely()
        handlerThread = null
        handler = null

        currentWidth = 0
        currentHeight = 0

        if (reportIdle) {
            onStateChanged(ScreenStatus("idle", 0, 0))
        }
    }
}
