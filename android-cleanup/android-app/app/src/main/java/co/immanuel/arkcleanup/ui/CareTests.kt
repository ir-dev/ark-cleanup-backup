/* The check-up's hands-on tests. Each opens the hardware only while its sheet is on screen and
 * lets go of it when the sheet closes. Nothing is recorded, stored or sent.
 */
package co.immanuel.arkcleanup.ui

import android.annotation.SuppressLint
import android.app.Activity
import android.bluetooth.BluetoothManager
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanResult
import android.content.Context
import android.content.Intent
import android.graphics.Matrix
import android.graphics.RectF
import android.graphics.SurfaceTexture
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.location.Location
import android.location.LocationListener
import android.location.LocationManager
import android.nfc.NfcAdapter
import android.os.Build
import android.os.Bundle
import android.os.CancellationSignal
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.provider.Settings
import android.util.Size
import android.view.Surface
import android.view.TextureView
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.data.MicMeter
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt

// ------------------------------------------------------------------ microphone

@Composable
fun MicSheet(onClose: () -> Unit) {
    val t = LocalTones.current
    val scope = rememberCoroutineScope()
    var level by remember { mutableDoubleStateOf(-100.0) }
    var status by remember { mutableStateOf("Opening the microphone…") }
    var result by remember { mutableStateOf("Speak, or tap the phone. The bar should move.") }
    var testing by remember { mutableStateOf(false) }
    val meter = remember { MicMeter { level = it } }
    var ready by remember { mutableStateOf(false) }
    DisposableEffect(Unit) {
        ready = meter.start()
        status = if (ready) "The microphone is on. Nothing is recorded or kept." else "No microphone answered. Another app may be using it."
        onDispose { meter.stop() }
    }
    Sheet(onClose) {
        SheetTitle("Microphone", status)
        ProgressLine(((level + 70) / 60).toFloat(), color = t.green)
        Note(result)
        SheetActions {
            LinkButton("Close", onClose, color = t.muted)
            MainButton("Test speaker and microphone together", {
                testing = true
                result = "Playing a test tone and listening for it…"
                scope.launch {
                    result = try {
                        val r = meter.toneTest()
                        if (r.heard) "The microphone heard the speaker clearly (" + r.gain + " dB above the room). Both work."
                        else "The tone was barely heard (" + r.gain + " dB above the room). Turn the volume up and try again; if it stays low, the speaker or microphone opening may be blocked."
                    } catch (e: Exception) { "The test could not run: " + (e.message ?: "") }
                    testing = false
                }
            }, enabled = ready && !testing)
        }
    }
}

// ------------------------------------------------------------------ cameras and torch

/** A live preview from one camera, straight to the screen. Nothing is captured. */
private class CameraTest(ctx: Context) {
    private val manager = ctx.getSystemService(CameraManager::class.java)
    private val thread = HandlerThread("ark-cleanup-camera").apply { start() }
    private val handler = Handler(thread.looper)
    private val main = Handler(Looper.getMainLooper())
    private var device: CameraDevice? = null
    private var session: CameraCaptureSession? = null
    private var builder: CaptureRequest.Builder? = null

    /** Camera ids, back cameras first. */
    fun ids(): List<String> = try {
        manager.cameraIdList.sortedBy { if (manager.getCameraCharacteristics(it).get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_BACK) 0 else 1 }
    } catch (e: Exception) { emptyList() }

    fun facing(id: String): String = when (manager.getCameraCharacteristics(id).get(CameraCharacteristics.LENS_FACING)) {
        CameraCharacteristics.LENS_FACING_BACK -> "Back camera"; CameraCharacteristics.LENS_FACING_FRONT -> "Front camera"; else -> "External camera"
    }
    fun hasFlash(id: String): Boolean = manager.getCameraCharacteristics(id).get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true

    fun previewSize(id: String): Size {
        val sizes = manager.getCameraCharacteristics(id).get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)?.getOutputSizes(SurfaceTexture::class.java) ?: return Size(640, 480)
        return sizes.filter { it.width <= 1440 && it.width * 3 == it.height * 4 }.maxByOrNull { it.width * it.height } ?: sizes.filter { it.width <= 1440 }.maxByOrNull { it.width * it.height } ?: sizes[0]
    }

    @SuppressLint("MissingPermission")   // the caller only opens this sheet once the camera permission is held
    fun open(id: String, texture: SurfaceTexture, size: Size, onState: (String) -> Unit) {
        close()
        try {
            manager.openCamera(id, object : CameraDevice.StateCallback() {
                override fun onOpened(cam: CameraDevice) {
                    device = cam
                    try {
                        texture.setDefaultBufferSize(size.width, size.height)
                        val surface = Surface(texture)
                        val b = cam.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW).apply { addTarget(surface) }
                        builder = b
                        @Suppress("DEPRECATION")
                        cam.createCaptureSession(listOf(surface), object : CameraCaptureSession.StateCallback() {
                            override fun onConfigured(s: CameraCaptureSession) {
                                session = s
                                try { s.setRepeatingRequest(b.build(), null, handler); main.post { onState("") } } catch (e: Exception) { main.post { onState("That camera did not answer.") } }
                            }
                            override fun onConfigureFailed(s: CameraCaptureSession) { main.post { onState("That camera did not answer.") } }
                        }, handler)
                    } catch (e: Exception) { main.post { onState("That camera did not answer.") } }
                }
                override fun onDisconnected(cam: CameraDevice) { cam.close(); if (device === cam) device = null }
                override fun onError(cam: CameraDevice, error: Int) { cam.close(); if (device === cam) device = null; main.post { onState("That camera is in use by another app, or did not answer.") } }
            }, handler)
        } catch (e: Exception) { onState("That camera could not be opened.") }
    }

    fun torch(on: Boolean): Boolean {
        val b = builder ?: return false
        val s = session ?: return false
        return try {
            b.set(CaptureRequest.FLASH_MODE, if (on) CaptureRequest.FLASH_MODE_TORCH else CaptureRequest.FLASH_MODE_OFF)
            s.setRepeatingRequest(b.build(), null, handler); true
        } catch (e: Exception) { false }
    }

    fun close() {
        try { session?.close() } catch (e: Exception) { /* already closed */ }
        try { device?.close() } catch (e: Exception) { /* already closed */ }
        session = null; device = null; builder = null
    }

    fun release() { close(); thread.quitSafely() }
}

/** Keeps the preview upright and unstretched whichever way the phone is held. */
private fun fit(view: TextureView, size: Size, rotation: Int) {
    val w = view.width.toFloat(); val h = view.height.toFloat()
    if (w == 0f || h == 0f) return
    val m = Matrix()
    val viewRect = RectF(0f, 0f, w, h)
    val cx = viewRect.centerX(); val cy = viewRect.centerY()
    if (rotation == Surface.ROTATION_90 || rotation == Surface.ROTATION_270) {
        val buffer = RectF(0f, 0f, size.height.toFloat(), size.width.toFloat())
        buffer.offset(cx - buffer.centerX(), cy - buffer.centerY())
        m.setRectToRect(viewRect, buffer, Matrix.ScaleToFit.FILL)
        val scale = maxOf(h / size.height, w / size.width)
        m.postScale(scale, scale, cx, cy)
        m.postRotate(90f * (rotation - 2), cx, cy)
    } else if (rotation == Surface.ROTATION_180) {
        m.postRotate(180f, cx, cy)
    }
    view.setTransform(m)
}

@Composable
fun CameraSheet(state: AppState, onClose: () -> Unit) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val cam = remember { CameraTest(ctx) }
    val ids = remember { cam.ids() }
    var index by remember { mutableIntStateOf(0) }
    var torch by remember { mutableStateOf(false) }
    var problem by remember { mutableStateOf("") }
    var texture by remember { mutableStateOf<SurfaceTexture?>(null) }
    var viewRef by remember { mutableStateOf<TextureView?>(null) }
    val id = ids.getOrNull(index)
    val size = remember(id) { if (id != null) cam.previewSize(id) else Size(640, 480) }
    val rotation = (ctx as? Activity)?.let { if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) it.display?.rotation else @Suppress("DEPRECATION") it.windowManager.defaultDisplay.rotation } ?: Surface.ROTATION_0
    val sideways = rotation == Surface.ROTATION_90 || rotation == Surface.ROTATION_270

    DisposableEffect(Unit) { onDispose { cam.release() } }
    LaunchedEffect(id, texture) {
        val tex = texture
        torch = false
        if (id != null && tex != null) cam.open(id, tex, size) { problem = it }
    }
    LaunchedEffect(viewRef, size, rotation) { viewRef?.let { v -> v.post { fit(v, size, rotation) } } }

    Sheet(onClose) {
        SheetTitle("Cameras", when {
            id == null -> "This device reports no camera."
            problem.isNotEmpty() -> problem
            else -> cam.facing(id) + " · " + (index + 1) + " of " + ids.size + ". Hazy or streaky? Wipe the lens."
        })
        // The picture keeps the camera's own shape and never grows taller than 380 dp, so the title above and the
        // buttons below stay on screen. (A fixed width here would force a height past that limit and cover them.)
        if (id != null) Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
            Box(Modifier.heightIn(max = 380.dp).aspectRatio(if (sideways) size.width.toFloat() / size.height else size.height.toFloat() / size.width)
                .clip(RoundedCornerShape(14.dp)).background(Color.Black)) {
            AndroidView(factory = { c ->
                TextureView(c).apply {
                    surfaceTextureListener = object : TextureView.SurfaceTextureListener {
                        override fun onSurfaceTextureAvailable(st: SurfaceTexture, w: Int, h: Int) { texture = st }
                        override fun onSurfaceTextureSizeChanged(st: SurfaceTexture, w: Int, h: Int) { fit(this@apply, size, rotation) }
                        override fun onSurfaceTextureDestroyed(st: SurfaceTexture): Boolean { cam.close(); texture = null; return true }
                        override fun onSurfaceTextureUpdated(st: SurfaceTexture) {}
                    }
                    viewRef = this
                }
            })
            }
        }
        SheetActions {
            LinkButton("Close", onClose, color = t.muted)
            if (id != null && cam.hasFlash(id)) SoftButton(if (torch) "Torch off" else "Torch", { val want = !torch; if (cam.torch(want)) torch = want else state.say("The torch did not respond.") })
            if (ids.size > 1) MainButton("Next camera", { index = (index + 1) % ids.size })
        }
    }
}

// ------------------------------------------------------------------ location

@SuppressLint("MissingPermission")   // the caller only opens this sheet once a location permission is held
@Composable
fun GpsSheet(onClose: () -> Unit) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    var fix by remember { mutableStateOf<Location?>(null) }
    var failed by remember { mutableStateOf("") }
    DisposableEffect(Unit) {
        val lm = ctx.getSystemService(LocationManager::class.java)
        val provider = listOf(LocationManager.GPS_PROVIDER, LocationManager.NETWORK_PROVIDER, LocationManager.PASSIVE_PROVIDER).firstOrNull { try { lm.isProviderEnabled(it) } catch (e: Exception) { false } }
        val cancel = CancellationSignal()
        var listener: LocationListener? = null
        if (provider == null) failed = "Location is switched off for this phone. Switch it on in the quick settings and try again."
        else try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                lm.getCurrentLocation(provider, cancel, ctx.mainExecutor) { loc -> if (loc != null) fix = loc else if (fix == null) failed = "The phone did not get a fix in time. Try again near a window." }
            } else {
                // Written out in full on purpose: before Android 11 the three status methods have no default,
                // and Android calls them (a provider switching on or off), so a one-method listener crashes there.
                val l = object : LocationListener {
                    override fun onLocationChanged(loc: Location) { fix = loc }
                    @Suppress("OVERRIDE_DEPRECATION")   // Android stopped calling this one in Android 10, but 8 and 9 still do
                    override fun onStatusChanged(provider: String?, status: Int, extras: Bundle?) {}
                    override fun onProviderEnabled(provider: String) {}
                    override fun onProviderDisabled(provider: String) { if (fix == null) failed = "Location was switched off while ARK Cleanup was waiting for a position." }
                }
                listener = l
                @Suppress("DEPRECATION") lm.requestSingleUpdate(provider, l, Looper.getMainLooper())
            }
        } catch (e: Exception) { failed = "The phone could not work out a position." }
        onDispose { cancel.cancel(); listener?.let { try { lm.removeUpdates(it) } catch (e: Exception) { /* never registered */ } } }
    }
    LaunchedEffect(Unit) { delay(25000); if (fix == null && failed.isEmpty()) failed = "The phone did not get a fix in time. Try again near a window." }
    Sheet(onClose) {
        val f = fix
        when {
            f != null -> {
                SheetTitle("Location works", "Accurate to about " + f.accuracy.roundToInt() + " m" + (if (f.accuracy <= 25) ", which means satellites are being received." else ". Near a window or outdoors it should tighten to under 20 m."))
                Facts(listOfNotNull("Latitude" to String.format(Locale.ROOT, "%.4f", f.latitude), "Longitude" to String.format(Locale.ROOT, "%.4f", f.longitude),
                    if (f.hasAltitude()) "Height" to f.altitude.roundToInt().toString() + " m" else null))
                Note("Shown only to you. ARK Cleanup does not store or send it.")
            }
            failed.isNotEmpty() -> SheetTitle("No position", failed)
            else -> Column(Modifier.fillMaxWidth().padding(vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                CircularProgressIndicator(color = t.accent)
                SheetTitle("Finding where you are…", "This can take up to 20 seconds indoors.")
            }
        }
        SheetActions { MainButton(if (f != null || failed.isNotEmpty()) "Done" else "Cancel", onClose) }
    }
}

// ------------------------------------------------------------------ motion, compass, light

@Composable
fun MotionSheet(onClose: () -> Unit) {
    val ctx = LocalContext.current
    var accel by remember { mutableStateOf<FloatArray?>(null) }
    var turning by remember { mutableStateOf<Float?>(null) }
    var heading by remember { mutableStateOf<Int?>(null) }
    var lux by remember { mutableStateOf<Float?>(null) }
    var near by remember { mutableStateOf<Boolean?>(null) }
    DisposableEffect(Unit) {
        val sm = ctx.getSystemService(SensorManager::class.java)
        val listener = object : SensorEventListener {
            override fun onSensorChanged(e: SensorEvent) {
                when (e.sensor.type) {
                    Sensor.TYPE_ACCELEROMETER -> accel = e.values.copyOf(3)
                    Sensor.TYPE_GYROSCOPE -> turning = Math.toDegrees((abs(e.values[0]) + abs(e.values[1]) + abs(e.values[2])).toDouble()).toFloat()
                    Sensor.TYPE_ROTATION_VECTOR -> {
                        val r = FloatArray(9); val o = FloatArray(3)
                        SensorManager.getRotationMatrixFromVector(r, e.values)
                        SensorManager.getOrientation(r, o)
                        heading = ((Math.toDegrees(o[0].toDouble()) + 360) % 360).roundToInt() % 360
                    }
                    Sensor.TYPE_LIGHT -> lux = e.values[0]
                    Sensor.TYPE_PROXIMITY -> near = e.values[0] < e.sensor.maximumRange
                }
            }
            override fun onAccuracyChanged(sensor: Sensor?, accuracy: Int) {}
        }
        for (type in listOf(Sensor.TYPE_ACCELEROMETER, Sensor.TYPE_GYROSCOPE, Sensor.TYPE_ROTATION_VECTOR, Sensor.TYPE_LIGHT, Sensor.TYPE_PROXIMITY)) {
            sm.getDefaultSensor(type)?.let { sm.registerListener(listener, it, SensorManager.SENSOR_DELAY_UI) }
        }
        onDispose { sm.unregisterListener(listener) }
    }
    fun f(v: Float?) = if (v == null) "–" else String.format(Locale.ROOT, "%.1f", v)
    Sheet(onClose) {
        SheetTitle("Motion, compass and light", if (accel != null) "The sensors are answering. Tilt and turn the phone: the numbers should follow." else "Waiting for the sensors… move the phone a little.")
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Readout(f(accel?.get(0)), "tilt left/right", Modifier.weight(1f)); Readout(f(accel?.get(1)), "tilt up/down", Modifier.weight(1f)); Readout(f(accel?.get(2)), "face up/down", Modifier.weight(1f))
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Readout(turning?.roundToInt()?.toString() ?: "–", "turning (°/s)", Modifier.weight(1f)); Readout(heading?.let { "$it°" } ?: "–", "compass", Modifier.weight(1f))
            Readout(lux?.roundToInt()?.toString() ?: "–", "light (lux)", Modifier.weight(1f))
        }
        Note("At rest, one of the tilt numbers reads about 9.8: that is gravity. Cover the top of the screen and the light number should fall" +
            (if (near != null) "; the proximity sensor currently says " + (if (near == true) "“something is close”." else "“nothing is close”.") else "."))
        SheetActions { MainButton("Done", onClose) }
    }
}

@Composable
private fun Readout(value: String, label: String, modifier: Modifier = Modifier) {
    val t = LocalTones.current
    Column(modifier.clip(RoundedCornerShape(12.dp)).background(t.soft).padding(vertical = 12.dp, horizontal = 6.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Text(value, fontSize = 22.sp, fontWeight = FontWeight.Bold)
        Muted(label, small = true)
    }
}

// ------------------------------------------------------------------ NFC

@Composable
fun NfcSheet(onClose: () -> Unit) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val ask = LocalAsk.current
    val adapter = remember { NfcAdapter.getDefaultAdapter(ctx) }
    var text by remember { mutableStateOf("") }
    val on = adapter?.isEnabled == true
    DisposableEffect(on) {
        val activity = ctx as? Activity
        if (on && activity != null) {
            adapter?.enableReaderMode(activity, { tag ->
                val id = tag.id?.joinToString(":") { String.format(Locale.ROOT, "%02X", it) } ?: ""
                activity.runOnUiThread { text = "The reader works. It read a tag" + (if (id.isNotEmpty()) " with the number $id." else ".") }
            }, NfcAdapter.FLAG_READER_NFC_A or NfcAdapter.FLAG_READER_NFC_B or NfcAdapter.FLAG_READER_NFC_F or NfcAdapter.FLAG_READER_NFC_V or NfcAdapter.FLAG_READER_SKIP_NDEF_CHECK, null)
        }
        onDispose { if (on && activity != null) try { adapter?.disableReaderMode(activity) } catch (e: Exception) { /* the activity is going away */ } }
    }
    Sheet(onClose) {
        if (!on) {
            SheetTitle("NFC is switched off", "Switch it on in Settings › Connected devices, then test again.")
            SheetActions { LinkButton("Close", onClose, color = t.muted); MainButton("Open NFC settings", { ask.open(Intent(Settings.ACTION_NFC_SETTINGS), null); onClose() }) }
        } else {
            Column(Modifier.fillMaxWidth().padding(vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                if (text.isEmpty()) CircularProgressIndicator(color = t.accent) else Ic("check", 40.dp, t.green)
                Text(if (text.isEmpty()) "Hold a tag to the back of the phone" else "NFC works", style = androidx.compose.material3.MaterialTheme.typography.headlineSmall, textAlign = TextAlign.Center)
                Muted(text.ifEmpty { "A contactless card, a transit card or an NFC sticker will do. Nothing is read from it but its number." })
            }
            SheetActions { MainButton(if (text.isEmpty()) "Close" else "Done", onClose) }
        }
    }
}

// ------------------------------------------------------------------ Bluetooth (Android 12+)

@SuppressLint("MissingPermission")   // the caller only opens this sheet once the nearby-devices permission is held
@Composable
fun BluetoothSheet(state: AppState, onClose: () -> Unit) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val ask = LocalAsk.current
    val adapter = remember { ctx.getSystemService(BluetoothManager::class.java)?.adapter }
    val on = try { adapter?.isEnabled == true } catch (e: SecurityException) { false }
    val seen = remember { mutableStateListOf<String>() }
    var count by remember { mutableIntStateOf(0) }
    var scanning by remember { mutableStateOf(on) }
    var problem by remember { mutableStateOf("") }
    DisposableEffect(on) {
        val scanner = if (on) adapter?.bluetoothLeScanner else null
        val addresses = HashSet<String>()
        val callback = object : ScanCallback() {
            override fun onScanResult(callbackType: Int, result: ScanResult) {
                if (!addresses.add(result.device.address)) return
                count = addresses.size
                result.scanRecord?.deviceName?.takeIf { it.isNotBlank() && it !in seen && seen.size < 8 }?.let { seen.add(it) }
            }
            override fun onScanFailed(errorCode: Int) { problem = "Android would not start looking (code $errorCode). Try again in a moment."; scanning = false }
        }
        try { scanner?.startScan(callback) } catch (e: Exception) { problem = "Android did not allow the search."; scanning = false }
        onDispose { try { scanner?.stopScan(callback) } catch (e: Exception) { /* Bluetooth was switched off meanwhile */ } }
    }
    LaunchedEffect(on) { if (on) { delay(8000); scanning = false } }
    Sheet(onClose) {
        when {
            !on -> SheetTitle("Bluetooth is switched off", "Switch it on in the quick settings, then test again.")
            problem.isNotEmpty() -> SheetTitle("Bluetooth", problem)
            else -> {
                SheetTitle(if (scanning) "Looking for nearby devices…" else if (count > 0) "Bluetooth works" else "Nothing answered",
                    if (count > 0) "The radio heard " + plural(count, "device") + " nearby." else if (scanning) "Headphones, watches, TVs and other phones all count." else "The radio is on but heard nothing. Switch on a pair of headphones nearby and try again.")
                if (scanning) androidx.compose.material3.LinearProgressIndicator(Modifier.fillMaxWidth(), color = t.accent, trackColor = t.soft)
                if (seen.isNotEmpty()) Pre(seen.joinToString("\n"))
                Note("ARK Cleanup only listens for the names devices broadcast. It does not connect to any of them and keeps no list.")
            }
        }
        SheetActions {
            if (!on) LinkButton("Bluetooth settings", { ask.open(Intent(Settings.ACTION_BLUETOOTH_SETTINGS), null); onClose() })
            MainButton(if (scanning && on) "Stop" else "Done", onClose)
        }
    }
}
