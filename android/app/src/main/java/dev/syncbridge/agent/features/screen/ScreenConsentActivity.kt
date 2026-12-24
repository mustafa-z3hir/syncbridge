package dev.syncbridge.agent.features.screen

import android.app.Activity
import android.content.Intent
import android.media.projection.MediaProjectionManager
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.result.contract.ActivityResultContracts
import dev.syncbridge.agent.service.SyncBridgeService

class ScreenConsentActivity : ComponentActivity() {

    private val consentLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        val serviceIntent = Intent(this, SyncBridgeService::class.java).apply {
            action = SyncBridgeService.ACTION_PROJECTION_RESULT
            putExtra(SyncBridgeService.EXTRA_RESULT_CODE, result.resultCode)
            putExtra(SyncBridgeService.EXTRA_RESULT_DATA, result.data)
        }
        startService(serviceIntent)
        finish()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null) {
            val mpm = getSystemService(MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            consentLauncher.launch(mpm.createScreenCaptureIntent())
        }
    }
}
