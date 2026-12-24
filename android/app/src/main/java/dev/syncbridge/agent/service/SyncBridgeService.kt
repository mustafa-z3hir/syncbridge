package dev.syncbridge.agent.service

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.Uri
import android.os.BatteryManager
import android.os.Binder
import android.os.Build
import android.os.IBinder
import android.provider.Settings
import android.view.KeyEvent
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import dev.syncbridge.agent.BuildConfig
import dev.syncbridge.agent.R
import dev.syncbridge.agent.crypto.CredentialStore
import dev.syncbridge.agent.crypto.PairedPc
import dev.syncbridge.agent.crypto.PinningTlsFactory
import dev.syncbridge.agent.features.apps.AppsRepository
import dev.syncbridge.agent.features.files.MediaStoreRepository
import dev.syncbridge.agent.features.input.SyncAccessibilityService
import dev.syncbridge.agent.features.notifications.SyncNotificationListener
import dev.syncbridge.agent.features.screen.ScreenConsentActivity
import dev.syncbridge.agent.features.screen.ScreenStreamer
import dev.syncbridge.agent.protocol.BackoffStrategy
import dev.syncbridge.agent.protocol.BinaryFrameKinds
import dev.syncbridge.agent.protocol.BinaryFrames
import dev.syncbridge.agent.protocol.DeviceInfo
import dev.syncbridge.agent.protocol.IncomingMessage
import dev.syncbridge.agent.protocol.NotificationItemDto
import dev.syncbridge.agent.protocol.PairingRequest
import dev.syncbridge.agent.protocol.ProtocolCodec
import dev.syncbridge.agent.protocol.ProtocolConstants
import dev.syncbridge.agent.protocol.ScreenStatus
import dev.syncbridge.agent.ui.MainActivity
import dev.syncbridge.agent.util.PermissionHelper
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit

enum class PcConnState {
    DISCONNECTED,
    CONNECTING,
    CONNECTED,
}

sealed class PairingResultState {
    data object Idle : PairingResultState()
    data object InProgress : PairingResultState()
    data class Success(val pcName: String) : PairingResultState()
    data class Error(val message: String) : PairingResultState()
}

class SyncBridgeService : Service() {

    inner class LocalBinder : Binder() {
        fun getService(): SyncBridgeService = this@SyncBridgeService
    }

    private val binder = LocalBinder()
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    private lateinit var credentialStore: CredentialStore
    private lateinit var adbHelper: AdbHelper
    private lateinit var mediaRepo: MediaStoreRepository
    private lateinit var screenStreamer: ScreenStreamer

    private val connections = ConcurrentHashMap<String, PcConnection>()
    private val _connectionStates = MutableStateFlow<Map<String, PcConnState>>(emptyMap())
    val connectionStates: StateFlow<Map<String, PcConnState>> = _connectionStates.asStateFlow()

    private val _pairingState = MutableStateFlow<PairingResultState>(PairingResultState.Idle)
    val pairingState: StateFlow<PairingResultState> = _pairingState.asStateFlow()

    @Volatile
    private var pendingScreenConfig: Triple<Int, Int, Int>? = null
    @Volatile
    private var screenStateOverride: ScreenStatus? = null
    private var screenDropJob: Job? = null
    private var projectionActive: Boolean = false
    private var startedFromBoot: Boolean = false

    private var networkCallback: ConnectivityManager.NetworkCallback? = null
    private var batteryReceiverRegistered = false
    private var periodicStatusJob: Job? = null

    private val batteryReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            broadcastStatusToAll()
        }
    }

    private val notifListener = object : SyncNotificationListener.Listener {
        override fun onNotificationPosted(item: NotificationItemDto) {
            val json = ProtocolCodec.encodeNotif(item)
            connections.values.forEach { it.sendText(json) }
        }

        override fun onNotificationRemoved(key: String) {
            val json = ProtocolCodec.encodeNotifRemoved(key)
            connections.values.forEach { it.sendText(json) }
        }
    }

    override fun onCreate() {
        super.onCreate()
        credentialStore = CredentialStore(this)
        adbHelper = AdbHelper(this)
        mediaRepo = MediaStoreRepository(this)
        screenStreamer = ScreenStreamer(
            context = this,
            onFrameReady = { bytes ->
                val bs = bytes.toByteString(0, bytes.size)
                connections.values.forEach { it.sendBinary(bs) }
            },
            canSendFrame = {
                connections.values.any { it.isSocketBufferEmpty() }
            },
            onStateChanged = { status ->
                screenStateOverride = null
                if (status.state != "streaming") {
                    if (projectionActive) {
                        projectionActive = false
                        updateForegroundNotification(includeMediaProjection = false)
                    }
                }
                broadcastStatusToAll()
            },
        )

        createNotificationChannels()
        SyncNotificationListener.eventListener = notifListener
        registerNetworkCallback()
        registerReceiver(batteryReceiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        batteryReceiverRegistered = true

        periodicStatusJob = serviceScope.launch {
            while (isActive) {
                delay(5 * 60 * 1000L)
                broadcastStatusToAll()
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        startedFromBoot = intent?.getBooleanExtra(EXTRA_FROM_BOOT, false) == true
        updateForegroundNotification(includeMediaProjection = projectionActive)

        when (intent?.action) {
            ACTION_PROJECTION_RESULT -> {
                val nm = getSystemService(NotificationManager::class.java)
                nm.cancel(NOTIF_ID_SCREEN_CONSENT)
                val resultCode = intent.getIntExtra(EXTRA_RESULT_CODE, Activity.RESULT_CANCELED)
                @Suppress("DEPRECATION")
                val data = intent.getParcelableExtra<Intent>(EXTRA_RESULT_DATA)
                val cfg = pendingScreenConfig ?: Triple(1280, 12, 60)
                if (resultCode == Activity.RESULT_OK && data != null) {
                    projectionActive = true
                    updateForegroundNotification(includeMediaProjection = true)
                    screenStreamer.start(resultCode, data, cfg.first, cfg.second, cfg.third)
                } else {
                    screenStateOverride = ScreenStatus("denied", 0, 0)
                    broadcastStatusToAll()
                }
            }
            ACTION_STOP_PROJECTION -> {
                screenStreamer.stop()
            }
        }

        syncConnectionsFromStore()
        if (credentialStore.isAutoEnableAdbWifi()) {
            adbHelper.enableAdbWifiIfPermitted()
        }

        return START_STICKY
    }

    override fun onBind(intent: Intent?): IBinder = binder

    override fun onDestroy() {
        SyncNotificationListener.eventListener = null
        periodicStatusJob?.cancel()
        screenDropJob?.cancel()
        screenStreamer.stop()
        mediaRepo.cancelAllUploads()
        adbHelper.stopDiscovery()
        if (batteryReceiverRegistered) {
            try {
                unregisterReceiver(batteryReceiver)
            } catch (_: Exception) {
            }
        }
        networkCallback?.let {
            try {
                val cm = getSystemService(CONNECTIVITY_SERVICE) as ConnectivityManager
                cm.unregisterNetworkCallback(it)
            } catch (_: Exception) {
            }
        }
        connections.values.forEach { it.close() }
        connections.clear()
        serviceScope.cancel()
        super.onDestroy()
    }

    fun syncConnectionsFromStore() {
        val pcs = credentialStore.getPairedPcs()
        val desiredIds = pcs.map { it.deviceId }.toSet()

        // Stop removed PCs
        connections.keys.filter { it !in desiredIds }.forEach { removedId ->
            connections.remove(removedId)?.close()
        }

        // Start missing PCs
        for (pc in pcs) {
            if (!connections.containsKey(pc.deviceId)) {
                val conn = PcConnection(pc)
                connections[pc.deviceId] = conn
                conn.start()
            }
        }
        updateAggregateNotification()
    }

    fun forgetPc(deviceId: String) {
        val conn = connections.remove(deviceId)
        conn?.sendText(ProtocolCodec.encodeUnpair())
        conn?.close()
        credentialStore.removePairedPc(deviceId)
        _connectionStates.value = _connectionStates.value - deviceId
        updateAggregateNotification()
    }

    fun resetPairingState() {
        _pairingState.value = PairingResultState.Idle
    }

    fun pairWithPc(req: PairingRequest) {
        _pairingState.value = PairingResultState.InProgress
        serviceScope.launch {
            val tls = PinningTlsFactory.create(req.fingerprint)
            val client = OkHttpClient.Builder()
                .sslSocketFactory(tls.sslSocketFactory, tls.trustManager)
                .hostnameVerifier(tls.hostnameVerifier)
                .connectTimeout(8, TimeUnit.SECONDS)
                .readTimeout(0, TimeUnit.MILLISECONDS)
                .build()

            var pairedSuccess = false
            var lastError = getString(R.string.pair_error_unreachable)

            for (host in req.hosts) {
                val result = attemptPairOnHost(client, host, req)
                if (result.isSuccess) {
                    val pc = result.getOrThrow()
                    credentialStore.upsertPairedPc(pc)
                    syncConnectionsFromStore()
                    _pairingState.value = PairingResultState.Success(pc.pcName)
                    pairedSuccess = true
                    break
                } else {
                    lastError = result.exceptionOrNull()?.message ?: lastError
                }
            }

            if (!pairedSuccess) {
                _pairingState.value = PairingResultState.Error(lastError)
            }
            client.dispatcher.executorService.shutdown()
        }
    }

    private suspend fun attemptPairOnHost(
        client: OkHttpClient,
        host: String,
        req: PairingRequest,
    ): Result<PairedPc> = kotlinx.coroutines.suspendCancellableCoroutine { cont ->
        val wsReq = Request.Builder().url("wss://$host/ws").build()
        val ws = client.newWebSocket(wsReq, object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                val pairMsg = ProtocolCodec.encodePair(req.token, buildDeviceInfo())
                webSocket.send(pairMsg)
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                when (val msg = ProtocolCodec.decode(text)) {
                    is IncomingMessage.Paired -> {
                        val pc = PairedPc(
                            deviceId = msg.deviceId,
                            deviceKey = msg.deviceKey,
                            fingerprint = req.fingerprint,
                            hosts = req.hosts,
                            lastGoodHost = host,
                            pcId = msg.pcId,
                            pcName = msg.pcName.ifBlank { req.pcName },
                        )
                        webSocket.close(1000, "paired")
                        if (cont.isActive) cont.resumeWith(Result.success(Result.success(pc)))
                    }
                    is IncomingMessage.Error -> {
                        webSocket.close(1000, msg.code)
                        val errMsg = "${msg.code}: ${msg.message}".trim(':', ' ')
                        if (cont.isActive) cont.resumeWith(Result.success(Result.failure(Exception(errMsg))))
                    }
                    else -> {}
                }
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                if (cont.isActive) {
                    cont.resumeWith(Result.success(Result.failure(t)))
                }
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                if (cont.isActive) {
                    cont.resumeWith(Result.success(Result.failure(Exception("closed:$code $reason"))))
                }
            }
        })
        cont.invokeOnCancellation { ws.cancel() }
    }

    fun broadcastStatusToAll() {
        val statusJson = buildStatusJson()
        connections.values.forEach { it.sendText(statusJson) }
    }

    private fun buildStatusJson(): String {
        val bm = getSystemService(BATTERY_SERVICE) as BatteryManager
        val batteryPct = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY).coerceIn(0, 100)
        val charging = bm.isCharging

        val networkType = currentNetworkType()
        val perms = PermissionHelper.inspect(this).toProtocol()
        val screen = screenStateOverride ?: screenStreamer.currentStatus()
        val adb = adbHelper.getStatus()

        return ProtocolCodec.encodeStatus(
            battery = batteryPct,
            charging = charging,
            network = networkType,
            permissions = perms,
            screen = screen,
            adb = adb,
        )
    }

    private fun currentNetworkType(): String {
        val cm = getSystemService(CONNECTIVITY_SERVICE) as ConnectivityManager
        val active = cm.activeNetwork ?: return "none"
        val caps = cm.getNetworkCapabilities(active) ?: return "none"
        return when {
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "wifi"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> "ethernet"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "cellular"
            else -> "none"
        }
    }

    private fun buildDeviceInfo(): DeviceInfo {
        val deviceName = try {
            Settings.Global.getString(contentResolver, Settings.Global.DEVICE_NAME)
        } catch (_: Exception) {
            null
        }?.takeIf { it.isNotBlank() } ?: Build.MODEL

        return DeviceInfo(
            name = deviceName,
            manufacturer = Build.MANUFACTURER,
            model = Build.MODEL,
            android = Build.VERSION.RELEASE ?: Build.VERSION.SDK_INT.toString(),
            sdk = Build.VERSION.SDK_INT,
            appVersion = BuildConfig.VERSION_NAME,
        )
    }

    private fun registerNetworkCallback() {
        val cm = getSystemService(CONNECTIVITY_SERVICE) as ConnectivityManager
        val req = NetworkRequest.Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .build()
        val cb = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                connections.values.forEach { it.onNetworkAvailable() }
                if (credentialStore.isAutoEnableAdbWifi()) {
                    adbHelper.enableAdbWifiIfPermitted()
                }
                broadcastStatusToAll()
            }

            override fun onLost(network: Network) {
                broadcastStatusToAll()
            }
        }
        networkCallback = cb
        try {
            cm.registerNetworkCallback(req, cb)
        } catch (_: Exception) {
        }
    }

    private fun createNotificationChannels() {
        val nm = getSystemService(NotificationManager::class.java)
        val serviceChannel = NotificationChannel(
            CHANNEL_SERVICE,
            getString(R.string.notif_channel_service_name),
            NotificationManager.IMPORTANCE_LOW,
        ).apply {
            description = getString(R.string.notif_channel_service_desc)
        }
        val screenChannel = NotificationChannel(
            CHANNEL_SCREEN_CONSENT,
            getString(R.string.notif_channel_screen_name),
            NotificationManager.IMPORTANCE_HIGH,
        ).apply {
            description = getString(R.string.notif_channel_screen_desc)
        }
        nm.createNotificationChannel(serviceChannel)
        nm.createNotificationChannel(screenChannel)
    }

    private fun updateAggregateNotification() {
        updateForegroundNotification(includeMediaProjection = projectionActive)
    }

    private fun updateForegroundNotification(includeMediaProjection: Boolean) {
        val pcs = credentialStore.getPairedPcs()
        val states = _connectionStates.value
        val connectedPc = pcs.firstOrNull { states[it.deviceId] == PcConnState.CONNECTED }
        val text = when {
            connectedPc != null -> getString(R.string.notif_connected, connectedPc.pcName)
            pcs.isNotEmpty() -> getString(R.string.notif_connecting, pcs.first().pcName)
            else -> getString(R.string.notif_idle)
        }

        val openIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )

        val notif: Notification = NotificationCompat.Builder(this, CHANNEL_SERVICE)
            .setSmallIcon(R.drawable.ic_syncbridge)
            .setContentTitle(getString(R.string.app_name))
            .setContentText(text)
            .setOngoing(true)
            .setContentIntent(openIntent)
            .build()

        val fgsType = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            var mask = ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE
            if (!startedFromBoot) {
                mask = mask or ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
            }
            if (includeMediaProjection) {
                mask = mask or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
            }
            mask
        } else {
            0
        }

        try {
            ServiceCompat.startForeground(this, NOTIF_ID_SERVICE, notif, fgsType)
        } catch (_: Exception) {
            // Fallback for Android 14/15 restrictions if a type is not currently eligible
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                try {
                    ServiceCompat.startForeground(
                        this,
                        NOTIF_ID_SERVICE,
                        notif,
                        ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE,
                    )
                } catch (_: Exception) {
                }
            }
        }
    }

    private fun requestScreenConsent(maxSize: Int, fps: Int, quality: Int) {
        pendingScreenConfig = Triple(maxSize, fps, quality)
        if (screenStreamer.isActive()) {
            screenStreamer.updateConfig(maxSize, fps, quality)
            return
        }

        screenStateOverride = ScreenStatus("awaiting_consent", 0, 0)
        broadcastStatusToAll()

        val consentIntent = Intent(this, ScreenConsentActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        val pi = PendingIntent.getActivity(
            this,
            101,
            consentIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )

        val notif = NotificationCompat.Builder(this, CHANNEL_SCREEN_CONSENT)
            .setSmallIcon(R.drawable.ic_syncbridge)
            .setContentTitle(getString(R.string.app_name))
            .setContentText(getString(R.string.notif_screen_consent))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(pi)
            .build()

        val nm = getSystemService(NotificationManager::class.java)
        nm.notify(NOTIF_ID_SCREEN_CONSENT, notif)

        // Launch directly if allowed (e.g. overlay permission granted or app in foreground)
        if (Settings.canDrawOverlays(this)) {
            try {
                startActivity(consentIntent)
            } catch (_: Exception) {
            }
        }
    }

    private inner class PcConnection(private val initialPc: PairedPc) {
        @Volatile
        private var pc: PairedPc = initialPc
        private val backoff = BackoffStrategy()
        private var loopJob: Job? = null
        private var heartbeatJob: Job? = null
        @Volatile
        private var currentWs: WebSocket? = null
        @Volatile
        private var stopped = false
        private val wakeupSignal = kotlinx.coroutines.channels.Channel<Unit>(
            kotlinx.coroutines.channels.Channel.CONFLATED
        )

        private val tls = PinningTlsFactory.create(initialPc.fingerprint)
        private val client = OkHttpClient.Builder()
            .sslSocketFactory(tls.sslSocketFactory, tls.trustManager)
            .hostnameVerifier(tls.hostnameVerifier)
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(0, TimeUnit.MILLISECONDS)
            .build()

        fun start() {
            loopJob = serviceScope.launch {
                while (!stopped && isActive) {
                    setConnState(PcConnState.CONNECTING)
                    var connectedCleanly = false
                    val hosts = pc.orderedHosts()
                    for (host in hosts) {
                        if (stopped) break
                        val sessionDone = kotlinx.coroutines.CompletableDeferred<Boolean>()
                        connectOnce(host, sessionDone)
                        val wasWelcomed = sessionDone.await()
                        if (wasWelcomed) {
                            connectedCleanly = true
                            break
                        }
                    }
                    if (stopped) break
                    setConnState(PcConnState.DISCONNECTED)
                    if (screenStreamer.isActive() && connections.values.none { _connectionStates.value[it.pc.deviceId] == PcConnState.CONNECTED }) {
                        scheduleScreenDropTimer()
                    }
                    val waitMs = if (connectedCleanly) 1000L else backoff.nextDelayMs()
                    kotlinx.coroutines.withTimeoutOrNull(waitMs) {
                        wakeupSignal.receive()
                    }
                }
            }
        }

        fun onNetworkAvailable() {
            backoff.reset()
            wakeupSignal.trySend(Unit)
        }

        fun sendText(text: String) {
            currentWs?.send(text)
        }

        fun sendBinary(bytes: ByteString) {
            currentWs?.send(bytes)
        }

        fun isSocketBufferEmpty(): Boolean {
            val ws = currentWs ?: return false
            return ws.queueSize() == 0L
        }

        fun close() {
            stopped = true
            heartbeatJob?.cancel()
            currentWs?.close(1000, "closed")
            currentWs = null
            loopJob?.cancel()
            wakeupSignal.close()
            client.dispatcher.executorService.shutdown()
        }

        private fun setConnState(state: PcConnState) {
            _connectionStates.value = _connectionStates.value + (pc.deviceId to state)
            updateAggregateNotification()
        }

        private fun scheduleScreenDropTimer() {
            screenDropJob?.cancel()
            screenDropJob = serviceScope.launch {
                delay(ProtocolConstants.SCREEN_DROP_GRACE_MS)
                val anyConnected = _connectionStates.value.values.any { it == PcConnState.CONNECTED }
                if (!anyConnected && screenStreamer.isActive()) {
                    screenStreamer.stop()
                }
            }
        }

        private fun connectOnce(host: String, sessionDone: kotlinx.coroutines.CompletableDeferred<Boolean>) {
            var welcomed = false
            val req = Request.Builder().url("wss://$host/ws").build()
            val ws = client.newWebSocket(req, object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    currentWs = webSocket
                    val hello = ProtocolCodec.encodeHello(pc.deviceId, pc.deviceKey, buildDeviceInfo())
                    webSocket.send(hello)
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    handleTextMessage(webSocket, host, text) {
                        welcomed = true
                    }
                }

                override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                    handleBinaryMessage(bytes.toByteArray())
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    heartbeatJob?.cancel()
                    if (currentWs === webSocket) currentWs = null
                    if (!sessionDone.isCompleted) sessionDone.complete(welcomed)
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    heartbeatJob?.cancel()
                    if (currentWs === webSocket) currentWs = null
                    if (!sessionDone.isCompleted) sessionDone.complete(welcomed)
                }
            })
            sessionDone.invokeOnCompletion {
                if (stopped) ws.cancel()
            }
        }

        private fun handleTextMessage(
            ws: WebSocket,
            host: String,
            raw: String,
            onWelcomed: () -> Unit,
        ) {
            val msg = ProtocolCodec.decode(raw) ?: return
            when (msg) {
                is IncomingMessage.Welcome -> {
                    onWelcomed()
                    backoff.reset()
                    screenDropJob?.cancel()
                    setConnState(PcConnState.CONNECTED)
                    credentialStore.updateLastGoodHost(pc.deviceId, host)
                    pc = pc.copy(lastGoodHost = host, pcId = msg.pcId, pcName = msg.pcName)

                    heartbeatJob?.cancel()
                    heartbeatJob = serviceScope.launch {
                        while (isActive && currentWs === ws) {
                            delay(ProtocolConstants.HEARTBEAT_INTERVAL_MS)
                            ws.send(ProtocolCodec.encodePing(System.currentTimeMillis()))
                        }
                    }

                    ws.send(buildStatusJson())
                    SyncNotificationListener.getInstance()?.let { listener ->
                        val items = listener.snapshot()
                        ws.send(ProtocolCodec.encodeNotifSnapshot(items))
                    }
                }
                is IncomingMessage.Error -> {
                    if (msg.code == "revoked") {
                        stopped = true
                        credentialStore.removePairedPc(pc.deviceId)
                        connections.remove(pc.deviceId)
                        _connectionStates.value = _connectionStates.value - pc.deviceId
                        ws.close(1000, "revoked")
                    } else if (msg.code == "auth_failed") {
                        stopped = true
                        ws.close(1000, "auth_failed")
                    }
                }
                is IncomingMessage.Pong -> {}
                is IncomingMessage.NotifReply -> {
                    val listener = SyncNotificationListener.getInstance()
                    val (ok, err) = listener?.reply(msg.key, msg.action, msg.text)
                        ?: (false to "listener_disabled")
                    ws.send(ProtocolCodec.encodeNotifResult(msg.key, ok, err))
                }
                is IncomingMessage.NotifAction -> {
                    val listener = SyncNotificationListener.getInstance()
                    val (ok, err) = listener?.triggerAction(msg.key, msg.action)
                        ?: (false to "listener_disabled")
                    ws.send(ProtocolCodec.encodeNotifResult(msg.key, ok, err))
                }
                is IncomingMessage.NotifDismiss -> {
                    val listener = SyncNotificationListener.getInstance()
                    val (ok, err) = listener?.dismiss(msg.key)
                        ?: (false to "listener_disabled")
                    ws.send(ProtocolCodec.encodeNotifResult(msg.key, ok, err))
                }
                is IncomingMessage.ScreenStart -> {
                    requestScreenConsent(msg.maxSize, msg.fps, msg.quality)
                }
                is IncomingMessage.ScreenStop -> {
                    screenStreamer.stop()
                }
                is IncomingMessage.ScreenConfig -> {
                    pendingScreenConfig = Triple(msg.maxSize, msg.fps, msg.quality)
                    screenStreamer.updateConfig(msg.maxSize, msg.fps, msg.quality)
                }
                is IncomingMessage.Tap,
                is IncomingMessage.LongPress,
                is IncomingMessage.Swipe,
                is IncomingMessage.Scroll,
                is IncomingMessage.Key,
                is IncomingMessage.TextAppend,
                is IncomingMessage.TextSet,
                is IncomingMessage.Backspace,
                is IncomingMessage.Enter -> {
                    val acc = SyncAccessibilityService.getInstance()
                    if (acc == null) {
                        ws.send(ProtocolCodec.encodeInputUnavailable())
                    } else {
                        acc.handleInput(msg)
                    }
                }
                is IncomingMessage.FilesList -> {
                    serviceScope.launch {
                        try {
                            val page = mediaRepo.listFiles(msg.root, msg.offset, msg.limit)
                            ws.send(ProtocolCodec.encodeFilesResult(msg.id, msg.root, page.total, page.items))
                        } catch (_: SecurityException) {
                            ws.send(ProtocolCodec.encodeFileError(msg.id, "permission_denied"))
                        } catch (_: Exception) {
                            ws.send(ProtocolCodec.encodeFileError(msg.id, "io"))
                        }
                    }
                }
                is IncomingMessage.ThumbGet -> {
                    serviceScope.launch {
                        val jpeg = mediaRepo.loadThumbnailJpeg(msg.root, msg.itemId)
                        if (jpeg != null) {
                            val frame = BinaryFrames.encodeIdPayload(BinaryFrameKinds.THUMBNAIL, msg.id, jpeg)
                            ws.send(frame.toByteString(0, frame.size))
                        }
                    }
                }
                is IncomingMessage.FileGet -> {
                    serviceScope.launch {
                        try {
                            val meta = mediaRepo.getFileMeta(msg.root, msg.itemId)
                            if (meta == null) {
                                ws.send(ProtocolCodec.encodeFileError(msg.id, "not_found"))
                                return@launch
                            }
                            ws.send(ProtocolCodec.encodeFileBegin(msg.id, meta.name, meta.size))
                            val sha256 = mediaRepo.streamFile(meta) { buf, len ->
                                val frame = BinaryFrames.encodeIdPayload(
                                    BinaryFrameKinds.FILE_DOWNLOAD_CHUNK,
                                    msg.id,
                                    buf,
                                    len,
                                )
                                ws.send(frame.toByteString(0, frame.size))
                            }
                            ws.send(ProtocolCodec.encodeFileEnd(msg.id, sha256))
                        } catch (_: SecurityException) {
                            ws.send(ProtocolCodec.encodeFileError(msg.id, "permission_denied"))
                        } catch (_: Exception) {
                            ws.send(ProtocolCodec.encodeFileError(msg.id, "io"))
                        }
                    }
                }
                is IncomingMessage.FilePutBegin -> {
                    val (ok, err) = mediaRepo.beginUpload(msg.id, msg.name, msg.mime)
                    if (!ok) {
                        ws.send(ProtocolCodec.encodeFilePutResult(msg.id, false, err))
                    }
                }
                is IncomingMessage.FilePutEnd -> {
                    val (ok, err) = mediaRepo.finishUpload(msg.id, msg.sha256)
                    ws.send(ProtocolCodec.encodeFilePutResult(msg.id, ok, err))
                }
                is IncomingMessage.AppsList -> {
                    serviceScope.launch {
                        val apps = AppsRepository.listLauncherApps(this@SyncBridgeService)
                        ws.send(ProtocolCodec.encodeAppsResult(msg.id, apps))
                    }
                }
                is IncomingMessage.AdbEnable -> {
                    adbHelper.enableAdbWifiIfPermitted()
                    ws.send(buildStatusJson())
                }
                is IncomingMessage.Ring -> {
                    RingHelper.ring(this@SyncBridgeService)
                }
                is IncomingMessage.OpenUrl -> {
                    openUrlSafe(msg.url)
                }
                is IncomingMessage.MediaKey -> {
                    handleMediaKey(msg.action)
                }
                is IncomingMessage.Paired,
                is IncomingMessage.Unknown -> {}
            }
        }

        private fun handleBinaryMessage(bytes: ByteArray) {
            val decoded = BinaryFrames.decodeIdPayload(bytes) ?: return
            if (decoded.kind == BinaryFrameKinds.FILE_UPLOAD_CHUNK) {
                mediaRepo.writeUploadChunk(decoded.id, decoded.payload)
            }
        }
    }

    private fun openUrlSafe(rawUrl: String) {
        val trimmed = rawUrl.trim()
        if (!trimmed.startsWith("http://", ignoreCase = true) &&
            !trimmed.startsWith("https://", ignoreCase = true)
        ) {
            return
        }
        try {
            val intent = Intent(Intent.ACTION_VIEW, Uri.parse(trimmed)).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            startActivity(intent)
        } catch (_: Exception) {
        }
    }

    private fun handleMediaKey(action: String) {
        val audio = getSystemService(Context.AUDIO_SERVICE) as? AudioManager ?: return
        when (action) {
            "vol_up" -> audio.adjustStreamVolume(AudioManager.STREAM_MUSIC, AudioManager.ADJUST_RAISE, AudioManager.FLAG_SHOW_UI)
            "vol_down" -> audio.adjustStreamVolume(AudioManager.STREAM_MUSIC, AudioManager.ADJUST_LOWER, AudioManager.FLAG_SHOW_UI)
            "mute" -> audio.adjustStreamVolume(AudioManager.STREAM_MUSIC, AudioManager.ADJUST_TOGGLE_MUTE, AudioManager.FLAG_SHOW_UI)
            "play_pause" -> dispatchMediaKey(audio, KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE)
            "next" -> dispatchMediaKey(audio, KeyEvent.KEYCODE_MEDIA_NEXT)
            "prev" -> dispatchMediaKey(audio, KeyEvent.KEYCODE_MEDIA_PREVIOUS)
        }
    }

    private fun dispatchMediaKey(audio: AudioManager, keyCode: Int) {
        audio.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_DOWN, keyCode))
        audio.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_UP, keyCode))
    }

    companion object {
        const val ACTION_PROJECTION_RESULT = "dev.syncbridge.agent.PROJECTION_RESULT"
        const val ACTION_STOP_PROJECTION = "dev.syncbridge.agent.STOP_PROJECTION"
        const val EXTRA_RESULT_CODE = "result_code"
        const val EXTRA_RESULT_DATA = "result_data"
        const val EXTRA_FROM_BOOT = "from_boot"

        private const val CHANNEL_SERVICE = "syncbridge_service"
        private const val CHANNEL_SCREEN_CONSENT = "syncbridge_screen"
        private const val NOTIF_ID_SERVICE = 1001
        private const val NOTIF_ID_SCREEN_CONSENT = 1002

        fun startService(context: Context, fromBoot: Boolean = false) {
            val intent = Intent(context, SyncBridgeService::class.java).apply {
                putExtra(EXTRA_FROM_BOOT, fromBoot)
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                context.startForegroundService(intent)
            } else {
                context.startService(intent)
            }
        }
    }
}
