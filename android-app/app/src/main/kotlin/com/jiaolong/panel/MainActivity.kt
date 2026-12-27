package com.jiaolong.panel

import android.annotation.SuppressLint
import android.app.Activity
import android.app.AlertDialog
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkRequest
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.InputType
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.webkit.JavascriptInterface
import android.webkit.WebChromeClient
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import java.net.HttpURLConnection
import java.net.URL
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

class MainActivity : Activity() {

    private companion object {
        const val PREFS_NAME = "jiaolong_panel_prefs"
        const val KEY_URL = "server_url"
        const val KEY_BACKUP_URL = "backup_url"
        const val KEY_CONFIGURED = "has_configured"
        const val KEY_KEEP_SCREEN_ON = "keep_screen_on"
        const val KEY_LOCK_LANDSCAPE = "lock_landscape"
        const val DEFAULT_LAN_URL = "http://192.168.1.100:5180"
        const val DEFAULT_BACKUP_URL = "http://127.0.0.1:5180"
        const val PROBE_INTERVAL_MS = 2000L
        const val FALLBACK_CHECK_INTERVAL_MS = 10000L
        const val PROBE_TIMEOUT_MS = 1500
    }

    private lateinit var webView: WebView
    private var primaryUrl: String = DEFAULT_LAN_URL
    private var backupUrl: String = DEFAULT_BACKUP_URL
    private var activeUrl: String = DEFAULT_LAN_URL
    private var keepScreenOn: Boolean = true
    private var lockLandscape: Boolean = false
    private var hasConfigured: Boolean = false

    private val mainHandler = Handler(Looper.getMainLooper())
    private val probeExecutor = Executors.newSingleThreadExecutor()
    private val probeInFlight = AtomicBoolean(false)

    @Volatile
    private var isActivityDestroyed = false

    @Volatile
    private var isOfflineMode = false

    @Volatile
    private var isPcOnline = false

    @Volatile
    private var hasJsBridgeSignal = false

    @Volatile
    private var currentLoadFailed = false

    private var connectivityManager: ConnectivityManager? = null
    private var networkCallback: Any? = null
    private var legacyNetworkReceiver: BroadcastReceiver? = null

    private fun isUiDead(): Boolean =
        isFinishing || isActivityDestroyed || (Build.VERSION.SDK_INT >= Build.VERSION_CODES.JELLY_BEAN_MR1 && isDestroyed)

    private inner class NativeBridge {
        @JavascriptInterface
        fun setConnectionState(connected: Boolean) {
            mainHandler.post {
                if (isUiDead()) return@post
                hasJsBridgeSignal = true
                stopOnlineCheck()
                if (isPcOnline != connected) {
                    isPcOnline = connected
                    updateKeepScreenOnFlag()
                }
            }
        }
    }

    private val offlineProbeRunnable = object : Runnable {
        override fun run() {
            if (!isOfflineMode || isUiDead()) return
            triggerProbeAndReconnect(scheduleNext = true)
        }
    }

    private val onlineCheckRunnable = object : Runnable {
        override fun run() {
            if (isOfflineMode || hasJsBridgeSignal || isUiDead()) return
            if (!probeInFlight.compareAndSet(false, true)) {
                scheduleNextOnlineCheck()
                return
            }

            val target = activeUrl
            probeExecutor.execute {
                val ok = try {
                    isServerReachable(target)
                } finally {
                    probeInFlight.set(false)
                }

                mainHandler.post {
                    if (isUiDead() || isOfflineMode || hasJsBridgeSignal) return@post
                    if (isPcOnline != ok) {
                        isPcOnline = ok
                        updateKeepScreenOnFlag()
                    }
                    scheduleNextOnlineCheck()
                }
            }
        }
    }

    @SuppressLint("SetJavaScriptEnabled", "AddJavascriptInterface")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        loadPreferences()
        activeUrl = primaryUrl
        applyWindowBehavior()

        val root = FrameLayout(this).apply {
            setBackgroundColor(Color.parseColor("#090D16"))
        }

        webView = WebView(this).apply {
            setBackgroundColor(Color.parseColor("#090D16"))
            overScrollMode = View.OVER_SCROLL_NEVER
            settings.apply {
                javaScriptEnabled = true
                domStorageEnabled = true
                useWideViewPort = true
                loadWithOverviewMode = true
                setSupportZoom(false)
                builtInZoomControls = false
                displayZoomControls = false
                cacheMode = WebSettings.LOAD_DEFAULT
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                    mixedContentMode = WebSettings.MIXED_CONTENT_ALWAYS_ALLOW
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.JELLY_BEAN_MR1) {
                    mediaPlaybackRequiresUserGesture = false
                }
            }

            addJavascriptInterface(NativeBridge(), "JiaoLongNative")

            webChromeClient = WebChromeClient()
            webViewClient = object : WebViewClient() {
                private fun handleCustomScheme(url: String?): Boolean {
                    return when (url) {
                        "jiaolong://retry" -> {
                            triggerProbeAndReconnect(scheduleNext = false)
                            true
                        }
                        "jiaolong://settings" -> {
                            showSettingsDialog()
                            true
                        }
                        else -> false
                    }
                }

                override fun shouldOverrideUrlLoading(
                    view: WebView?,
                    request: WebResourceRequest?
                ): Boolean {
                    return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                        handleCustomScheme(request?.url?.toString())
                    } else {
                        false
                    }
                }

                @Deprecated("Deprecated in Java")
                override fun shouldOverrideUrlLoading(view: WebView?, url: String?): Boolean =
                    handleCustomScheme(url)

                override fun onPageStarted(view: WebView?, url: String?, favicon: Bitmap?) {
                    super.onPageStarted(view, url, favicon)
                    if (url != null && url.startsWith("http", ignoreCase = true)) {
                        currentLoadFailed = false
                        hasJsBridgeSignal = false
                        isPcOnline = false
                        updateKeepScreenOnFlag()
                    }
                }

                override fun onPageFinished(view: WebView?, url: String?) {
                    super.onPageFinished(view, url)
                    if (!currentLoadFailed && url != null && url.startsWith("http", ignoreCase = true)) {
                        stopOfflineProbe()
                        if (!hasJsBridgeSignal) {
                            isPcOnline = true
                            updateKeepScreenOnFlag()
                            scheduleNextOnlineCheck()
                        }
                    }
                }

                override fun onReceivedError(
                    view: WebView?,
                    request: WebResourceRequest?,
                    error: WebResourceError?
                ) {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M && request?.isForMainFrame == true) {
                        currentLoadFailed = true
                        val reason = error?.description?.toString() ?: "无法连接到服务器"
                        enterOfflineMode(reason)
                    }
                }

                @Deprecated("Deprecated in Java")
                override fun onReceivedError(
                    view: WebView?,
                    errorCode: Int,
                    description: String?,
                    failingUrl: String?
                ) {
                    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M &&
                        failingUrl != null &&
                        failingUrl.startsWith("http", ignoreCase = true)
                    ) {
                        currentLoadFailed = true
                        enterOfflineMode(description ?: "无法连接到服务器 ($errorCode)")
                    }
                }
            }
        }

        val settingsFab = Button(this).apply {
            text = "⚙"
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 15f)
            setTextColor(Color.parseColor("#E2E8F0"))
            alpha = 0.28f
            val bg = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(Color.parseColor("#CC111827"))
                setStroke(dp(1), Color.parseColor("#5500E5FF"))
            }
            @Suppress("DEPRECATION")
            setBackgroundDrawable(bg)
            setPadding(0, 0, 0, 0)
            setOnClickListener { showSettingsDialog() }
        }

        val fabSize = dp(38)
        val fabParams = FrameLayout.LayoutParams(fabSize, fabSize, Gravity.BOTTOM or Gravity.RIGHT).apply {
            rightMargin = dp(14)
            bottomMargin = dp(14)
        }

        root.addView(
            webView,
            FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT,
                FrameLayout.LayoutParams.MATCH_PARENT
            )
        )
        root.addView(settingsFab, fabParams)
        setContentView(root)

        applyImmersiveMode()
        registerNetworkWatcher()

        loadUrlSmart()
        if (!hasConfigured) {
            showSettingsDialog()
        }
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        if (::webView.isInitialized && webView.canGoBack()) {
            webView.goBack()
        } else {
            @Suppress("DEPRECATION")
            super.onBackPressed()
        }
    }

    override fun onResume() {
        super.onResume()
        webView.onResume()
        applyImmersiveMode()
        updateKeepScreenOnFlag()
        if (isOfflineMode) {
            triggerProbeAndReconnect(scheduleNext = true)
        } else {
            notifyWebViewOnline()
            if (!hasJsBridgeSignal) {
                scheduleNextOnlineCheck()
            }
        }
    }

    override fun onPause() {
        webView.onPause()
        mainHandler.removeCallbacks(offlineProbeRunnable)
        stopOnlineCheck()
        super.onPause()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            applyImmersiveMode()
        }
    }

    override fun onDestroy() {
        isActivityDestroyed = true
        stopOnlineCheck()
        stopOfflineProbe()
        unregisterNetworkWatcher()
        probeExecutor.shutdownNow()
        webView.destroy()
        super.onDestroy()
    }

    private fun loadPreferences() {
        val prefs = getSharedPreferences(PREFS_NAME, MODE_PRIVATE)
        primaryUrl = prefs.getString(KEY_URL, DEFAULT_LAN_URL) ?: DEFAULT_LAN_URL
        backupUrl = prefs.getString(KEY_BACKUP_URL, DEFAULT_BACKUP_URL) ?: DEFAULT_BACKUP_URL
        hasConfigured = prefs.getBoolean(KEY_CONFIGURED, false)
        keepScreenOn = prefs.getBoolean(KEY_KEEP_SCREEN_ON, true)
        lockLandscape = prefs.getBoolean(KEY_LOCK_LANDSCAPE, false)
    }

    private fun savePreferences() {
        getSharedPreferences(PREFS_NAME, MODE_PRIVATE).edit()
            .putString(KEY_URL, primaryUrl)
            .putString(KEY_BACKUP_URL, backupUrl)
            .putBoolean(KEY_CONFIGURED, true)
            .putBoolean(KEY_KEEP_SCREEN_ON, keepScreenOn)
            .putBoolean(KEY_LOCK_LANDSCAPE, lockLandscape)
            .apply()
        hasConfigured = true
    }

    private fun updateKeepScreenOnFlag() {
        if (keepScreenOn && isPcOnline) {
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
    }

    private fun applyWindowBehavior() {
        updateKeepScreenOnFlag()
        requestedOrientation = if (lockLandscape) {
            ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        } else {
            ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        }
    }

    @Suppress("DEPRECATION")
    private fun applyImmersiveMode() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            window.attributes = window.attributes.apply {
                layoutInDisplayCutoutMode =
                    WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
            }
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            window.setDecorFitsSystemWindows(false)
            window.insetsController?.apply {
                systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
                hide(WindowInsets.Type.systemBars())
                setSystemBarsAppearance(
                    0,
                    WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or
                        WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
                )
            }
        } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.KITKAT) {
            window.decorView.systemUiVisibility = (
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                    or View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                    or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                    or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                    or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                    or View.SYSTEM_UI_FLAG_FULLSCREEN
                )
        } else {
            window.addFlags(WindowManager.LayoutParams.FLAG_FULLSCREEN)
            window.decorView.systemUiVisibility = (
                View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                    or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                    or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                    or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                    or View.SYSTEM_UI_FLAG_FULLSCREEN
                    or View.SYSTEM_UI_FLAG_LOW_PROFILE
                )
        }
    }

    private fun loadUrlSmart() {
        primaryUrl = normalizeUrl(primaryUrl, DEFAULT_LAN_URL)
        backupUrl = normalizeUrl(backupUrl, DEFAULT_BACKUP_URL)
        activeUrl = primaryUrl
        webView.loadUrl(activeUrl)
    }

    private fun normalizeUrl(raw: String, fallback: String): String {
        val trimmed = raw.trim().trimEnd('/')
        if (trimmed.isEmpty()) return fallback
        return if (trimmed.startsWith("http://", ignoreCase = true) ||
            trimmed.startsWith("https://", ignoreCase = true)
        ) {
            trimmed
        } else {
            "http://$trimmed"
        }
    }

    private fun enterOfflineMode(reason: String) {
        isPcOnline = false
        hasJsBridgeSignal = false
        updateKeepScreenOnFlag()
        stopOnlineCheck()
        if (isOfflineMode) return
        isOfflineMode = true
        showOfflineFallback(reason)
        scheduleNextProbe(PROBE_INTERVAL_MS)
    }

    private fun stopOfflineProbe() {
        isOfflineMode = false
        mainHandler.removeCallbacks(offlineProbeRunnable)
    }

    private fun scheduleNextProbe(delayMs: Long) {
        mainHandler.removeCallbacks(offlineProbeRunnable)
        if (isOfflineMode && !isUiDead()) {
            mainHandler.postDelayed(offlineProbeRunnable, delayMs)
        }
    }

    private fun scheduleNextOnlineCheck() {
        mainHandler.removeCallbacks(onlineCheckRunnable)
        if (!isOfflineMode && !hasJsBridgeSignal && !isUiDead()) {
            mainHandler.postDelayed(onlineCheckRunnable, FALLBACK_CHECK_INTERVAL_MS)
        }
    }

    private fun stopOnlineCheck() {
        mainHandler.removeCallbacks(onlineCheckRunnable)
    }

    private fun triggerProbeAndReconnect(scheduleNext: Boolean) {
        if (!probeInFlight.compareAndSet(false, true)) {
            return
        }

        val candidates = listOf(primaryUrl, backupUrl)
            .map { it.trim().trimEnd('/') }
            .filter { it.isNotEmpty() }
            .distinct()

        probeExecutor.execute {
            var reachableUrl: String? = null
            try {
                for (candidate in candidates) {
                    if (isServerReachable(candidate)) {
                        reachableUrl = candidate
                        break
                    }
                }
            } finally {
                probeInFlight.set(false)
            }

            mainHandler.post {
                if (isUiDead()) return@post
                if (reachableUrl != null) {
                    stopOfflineProbe()
                    activeUrl = reachableUrl
                    currentLoadFailed = false
                    webView.loadUrl(reachableUrl)
                } else if (scheduleNext && isOfflineMode) {
                    scheduleNextProbe(PROBE_INTERVAL_MS)
                }
            }
        }
    }

    private fun isServerReachable(baseUrl: String): Boolean {
        var conn: HttpURLConnection? = null
        return try {
            val url = URL("$baseUrl/api/status")
            conn = (url.openConnection() as HttpURLConnection).apply {
                connectTimeout = PROBE_TIMEOUT_MS
                readTimeout = PROBE_TIMEOUT_MS
                requestMethod = "GET"
                useCaches = false
            }
            conn.responseCode in 200..399
        } catch (_: Exception) {
            false
        } finally {
            conn?.disconnect()
        }
    }

    private fun notifyWebViewOnline() {
        mainHandler.post {
            if (!isUiDead() && !isOfflineMode) {
                val js = "try{window.dispatchEvent(new Event('online'));}catch(e){}"
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.KITKAT) {
                    webView.evaluateJavascript(js, null)
                } else {
                    webView.loadUrl("javascript:$js")
                }
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun registerNetworkWatcher() {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return
                connectivityManager = cm
                val callback = object : ConnectivityManager.NetworkCallback() {
                    override fun onAvailable(network: Network) {
                        mainHandler.post {
                            if (isOfflineMode) {
                                triggerProbeAndReconnect(scheduleNext = true)
                            } else {
                                notifyWebViewOnline()
                            }
                        }
                    }

                    override fun onLost(network: Network) {
                        mainHandler.post {
                            if (!hasJsBridgeSignal && isPcOnline) {
                                isPcOnline = false
                                updateKeepScreenOnFlag()
                            }
                        }
                    }
                }
                networkCallback = callback
                cm.registerNetworkCallback(NetworkRequest.Builder().build(), callback)
            } else {
                val receiver = object : BroadcastReceiver() {
                    override fun onReceive(context: Context?, intent: Intent?) {
                        val cm = context?.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager
                        val connected = cm?.activeNetworkInfo?.isConnected == true
                        mainHandler.post {
                            if (connected) {
                                if (isOfflineMode) {
                                    triggerProbeAndReconnect(scheduleNext = true)
                                } else {
                                    notifyWebViewOnline()
                                }
                            } else if (!hasJsBridgeSignal && isPcOnline) {
                                isPcOnline = false
                                updateKeepScreenOnFlag()
                            }
                        }
                    }
                }
                legacyNetworkReceiver = receiver
                registerReceiver(receiver, IntentFilter(ConnectivityManager.CONNECTIVITY_ACTION))
            }
        } catch (_: Exception) {
            // Some restricted ROMs may deny callback registration; polling still covers recovery.
        }
    }

    private fun unregisterNetworkWatcher() {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                val cm = connectivityManager
                val cb = networkCallback as? ConnectivityManager.NetworkCallback
                if (cm != null && cb != null) {
                    cm.unregisterNetworkCallback(cb)
                }
                networkCallback = null
            }
            val receiver = legacyNetworkReceiver
            if (receiver != null) {
                unregisterReceiver(receiver)
                legacyNetworkReceiver = null
            }
        } catch (_: Exception) {
            // Ignore unregister errors.
        }
    }

    private fun showOfflineFallback(reason: String) {
        val safePrimary = primaryUrl.replace("<", "&lt;").replace(">", "&gt;")
        val safeBackup = backupUrl.replace("<", "&lt;").replace(">", "&gt;")
        val safeReason = reason.replace("<", "&lt;").replace(">", "&gt;")
        val html = """
            <!doctype html>
            <html lang="zh-CN">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width,initial-scale=1" />
              <style>
                body {
                  margin: 0; padding: 20px;
                  background: #090d16; color: #f1f5f9;
                  font-family: sans-serif;
                }
                .card {
                  max-width: 480px; margin: 12% auto 0; padding: 24px; border-radius: 16px;
                  background: #111827; border: 1px solid #2b364a;
                }
                h1 { margin: 0 0 10px; font-size: 20px; color: #00e5ff; }
                p { margin: 0 0 10px; font-size: 14px; color: #94a3b8; line-height: 1.5; word-break: break-all; }
                .pulse { color: #4ade80; font-weight: 600; }
                .actions { margin-top: 16px; }
                a {
                  display: inline-block; padding: 11px 18px; border-radius: 10px; text-decoration: none;
                  font-weight: 600; font-size: 14px; margin-right: 10px; margin-bottom: 8px;
                }
                .primary { background: #00e5ff; color: #04131a; }
                .secondary { background: #1e293b; color: #f1f5f9; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>正在自动重连电脑控制台…</h1>
                <p class="pulse">每 2 秒自动探测主/备地址；电脑离线期间已允许平板自动熄屏。</p>
                <p>主地址：<code>$safePrimary</code></p>
                <p>备用地址：<code>$safeBackup</code></p>
                <p>最近状态：$safeReason</p>
                <div class="actions">
                  <a class="primary" href="jiaolong://retry">立即重连</a>
                  <a class="secondary" href="jiaolong://settings">修改地址</a>
                </div>
              </div>
            </body>
            </html>
        """.trimIndent()
        webView.loadDataWithBaseURL(null, html, "text/html", "utf-8", null)
    }

    private fun showSettingsDialog() {
        val container = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(20), dp(14), dp(20), dp(8))
        }

        val primaryLabel = TextView(this).apply {
            text = "主地址（局域网 Wi-Fi IP）："
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
        }

        val urlInput = EditText(this).apply {
            setText(primaryUrl)
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            setHint(DEFAULT_LAN_URL)
            setSingleLine(true)
        }

        val backupLabel = TextView(this).apply {
            text = "备用地址（主地址不通时自动切换，例如 USB）："
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
            setPadding(0, dp(8), 0, 0)
        }

        val backupInput = EditText(this).apply {
            setText(backupUrl)
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            setHint(DEFAULT_BACKUP_URL)
            setSingleLine(true)
        }

        val usbBtn = Button(this).apply {
            text = "将主地址设为 USB 有线 (127.0.0.1:5180)"
            setOnClickListener { urlInput.setText(DEFAULT_BACKUP_URL) }
        }

        val keepOnCheck = CheckBox(this).apply {
            text = "电脑在线时保持屏幕常亮（离线允许自动熄屏）"
            isChecked = keepScreenOn
        }

        val landscapeCheck = CheckBox(this).apply {
            text = "锁定横屏显示"
            isChecked = lockLandscape
        }

        container.addView(primaryLabel)
        container.addView(urlInput)
        container.addView(backupLabel)
        container.addView(backupInput)
        container.addView(usbBtn)
        container.addView(keepOnCheck)
        container.addView(landscapeCheck)

        val dialog = AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
            .setTitle("蛟龙副屏连接设置")
            .setView(container)
            .setPositiveButton("保存并连接") { _, _ ->
                primaryUrl = normalizeUrl(urlInput.text.toString(), DEFAULT_LAN_URL)
                backupUrl = normalizeUrl(backupInput.text.toString(), DEFAULT_BACKUP_URL)
                keepScreenOn = keepOnCheck.isChecked
                lockLandscape = landscapeCheck.isChecked
                savePreferences()
                applyWindowBehavior()
                applyImmersiveMode()
                stopOfflineProbe()
                loadUrlSmart()
            }
            .setNeutralButton("刷新当前页") { _, _ ->
                applyImmersiveMode()
                if (isOfflineMode) {
                    triggerProbeAndReconnect(scheduleNext = true)
                } else {
                    webView.reload()
                }
            }
            .setNegativeButton("取消") { _, _ ->
                applyImmersiveMode()
            }
            .create()
        dialog.setOnDismissListener { applyImmersiveMode() }
        dialog.show()
    }

    private fun dp(value: Int): Int =
        TypedValue.applyDimension(
            TypedValue.COMPLEX_UNIT_DIP,
            value.toFloat(),
            resources.displayMetrics
        ).toInt()
}
