/* What the phone reports about itself, for the device check-up. Reading these needs no permission
 * beyond the two "normal" ones in the manifest (network state, and Bluetooth on Android 11 and older).
 * Nothing is stored or sent.
 */
package co.immanuel.arkcleanup.data

import android.app.ActivityManager
import android.bluetooth.BluetoothManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.hardware.Sensor
import android.hardware.SensorManager
import android.hardware.biometrics.BiometricManager
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.hardware.usb.UsbManager
import android.location.LocationManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.nfc.NfcAdapter
import android.os.BatteryManager
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import android.view.Display
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.plural
import java.util.Locale
import kotlin.math.roundToInt

/** One line of the check-up: what was read, and whether the part exists at all. */
class Fact(val text: String, val present: Boolean = true)

class Device(private val ctx: Context) {
    private val pm = ctx.packageManager

    /** "Pixel 8" */
    val model: String = run {
        val maker = Build.MANUFACTURER.orEmpty()
        val model = Build.MODEL.orEmpty().ifBlank { "this phone" }
        if (maker.isBlank() || maker.equals("unknown", true) || model.lowercase().startsWith(maker.lowercase()) || maker.equals("Google", true)) model
        else maker.replaceFirstChar { it.uppercase() } + " " + model
    }
    val os: String = "Android " + Build.VERSION.RELEASE

    fun battery(): Fact {
        val i = ctx.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED)) ?: return Fact("Android will not say", false)
        val level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1); val scale = i.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
        val status = i.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
        val charging = status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL
        val health = when (i.getIntExtra(BatteryManager.EXTRA_HEALTH, 0)) {
            BatteryManager.BATTERY_HEALTH_GOOD -> "health good"
            BatteryManager.BATTERY_HEALTH_OVERHEAT -> "too hot"
            BatteryManager.BATTERY_HEALTH_DEAD -> "worn out"
            BatteryManager.BATTERY_HEALTH_OVER_VOLTAGE -> "over voltage"
            BatteryManager.BATTERY_HEALTH_COLD -> "too cold"
            BatteryManager.BATTERY_HEALTH_UNSPECIFIED_FAILURE -> "reports a fault"
            else -> ""
        }
        val temp = i.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, Int.MIN_VALUE)
        val parts = ArrayList<String>()
        parts.add((if (level >= 0 && scale > 0) "${(100.0 * level / scale).roundToInt()}%" else "?") + (if (charging) ", charging" else ", on battery"))
        if (health.isNotEmpty()) parts.add(health)
        if (temp != Int.MIN_VALUE && temp > 0) parts.add(String.format(Locale.ROOT, "%.1f °C", temp / 10.0))
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            val cycles = i.getIntExtra(BatteryManager.EXTRA_CYCLE_COUNT, 0)
            if (cycles > 0) parts.add(plural(cycles, "charge cycle"))
        }
        return Fact(parts.joinToString(" · "))
    }

    fun memory(): Fact {
        val mi = ActivityManager.MemoryInfo()
        ctx.getSystemService(ActivityManager::class.java).getMemoryInfo(mi)
        val chip = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) Build.SOC_MODEL.takeIf { it.isNotBlank() && it != Build.UNKNOWN } else null
        return Fact(human(mi.totalMem) + " of memory (" + human(mi.availMem) + " free), " + plural(Runtime.getRuntime().availableProcessors(), "processor core") + (if (chip != null) ", $chip" else ""))
    }

    fun screen(display: Display?): Fact {
        val m = ctx.resources.displayMetrics
        var w = m.widthPixels; var h = m.heightPixels
        val mode = display?.mode
        if (mode != null) { w = mode.physicalWidth; h = mode.physicalHeight }
        val hz = display?.refreshRate?.roundToInt() ?: 0
        val maxHz = display?.supportedModes?.maxOfOrNull { it.refreshRate }?.roundToInt() ?: hz
        return Fact("${minOf(w, h)} × ${maxOf(w, h)} pixels" + (if (hz > 0) ", $hz Hz" + (if (maxHz > hz) " (up to $maxHz)" else "") else "") + ", ${m.densityDpi} dpi")
    }

    fun network(): Fact {
        val cm = ctx.getSystemService(ConnectivityManager::class.java)
        val caps = cm.getNetworkCapabilities(cm.activeNetwork ?: return Fact("Offline")) ?: return Fact("Offline")
        val kind = when {
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "Wi-Fi"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "Mobile data"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> "Cable"
            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) -> "VPN"
            else -> "Online"
        }
        val metered = !caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
        val down = caps.linkDownstreamBandwidthKbps
        return Fact(kind + (if (metered) ", metered" else ", not metered") + (if (down > 0) ", about " + (if (down >= 1000) "${down / 1000} Mbit/s" else "$down kbit/s") else "") +
            ". ARK Cleanup itself never goes online.")
    }

    fun touch(): Fact {
        val text = when {
            pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN_MULTITOUCH_JAZZHAND) -> "Feels five or more fingers at once"
            pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN_MULTITOUCH_DISTINCT) -> "Feels at least two fingers at once"
            pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN) -> "Touch screen present"
            else -> return Fact("No touch screen reported", false)
        }
        return Fact(text)
    }

    fun vibrator(): Vibrator? {
        val v = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) ctx.getSystemService(VibratorManager::class.java)?.defaultVibrator
        else @Suppress("DEPRECATION") ctx.getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator
        return v?.takeIf { it.hasVibrator() }
    }

    fun buzz(pattern: LongArray, repeat: Int = -1) { try { vibrator()?.vibrate(VibrationEffect.createWaveform(pattern, repeat)) } catch (e: Exception) { /* switched off by the person */ } }
    fun stopBuzz() { try { vibrator()?.cancel() } catch (e: Exception) { /* nothing running */ } }

    fun hasMicrophone(): Boolean = pm.hasSystemFeature(PackageManager.FEATURE_MICROPHONE)
    fun hasCamera(): Boolean = pm.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)

    fun cameras(): Fact {
        if (!hasCamera()) return Fact("This phone has no camera", false)
        return try {
            val cm = ctx.getSystemService(CameraManager::class.java)
            var back = 0; var front = 0; var other = 0; var flash = false
            for (id in cm.cameraIdList) {
                val c = cm.getCameraCharacteristics(id)
                when (c.get(CameraCharacteristics.LENS_FACING)) {
                    CameraCharacteristics.LENS_FACING_BACK -> back++
                    CameraCharacteristics.LENS_FACING_FRONT -> front++
                    else -> other++
                }
                if (c.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true) flash = true
            }
            val bits = listOfNotNull(if (back > 0) "$back back" else null, if (front > 0) "$front front" else null, if (other > 0) "$other external" else null)
            Fact(plural(back + front + other, "camera") + (if (bits.isNotEmpty()) " (" + bits.joinToString(", ") + ")" else "") + (if (flash) ", torch" else ", no torch"))
        } catch (e: Exception) { Fact("Live preview of each lens") }
    }

    fun gps(): Fact {
        val lm = ctx.getSystemService(LocationManager::class.java)
        if (!pm.hasSystemFeature(PackageManager.FEATURE_LOCATION)) return Fact("This phone has no location hardware", false)
        val gps = pm.hasSystemFeature(PackageManager.FEATURE_LOCATION_GPS)
        val on = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) try { lm.isLocationEnabled } catch (e: Exception) { true }
            else lm.isProviderEnabled(LocationManager.GPS_PROVIDER) || lm.isProviderEnabled(LocationManager.NETWORK_PROVIDER)
        return Fact((if (gps) "Satellite receiver present" else "Network location only") + (if (on) "" else " · Location is switched off"))
    }

    fun sensors(): Fact {
        val sm = ctx.getSystemService(SensorManager::class.java)
        val have = listOf(Sensor.TYPE_ACCELEROMETER to "tilt", Sensor.TYPE_GYROSCOPE to "rotation", Sensor.TYPE_MAGNETIC_FIELD to "compass", Sensor.TYPE_LIGHT to "light",
            Sensor.TYPE_PROXIMITY to "proximity", Sensor.TYPE_PRESSURE to "air pressure").filter { sm.getDefaultSensor(it.first) != null }.map { it.second }
        val all = sm.getSensorList(Sensor.TYPE_ALL).size
        if (all == 0) return Fact("No sensors reported", false)
        return Fact(have.joinToString(", ").replaceFirstChar { it.uppercase() } + " · " + plural(all, "sensor") + " in all")
    }

    fun bluetooth(): Fact {
        if (!pm.hasSystemFeature(PackageManager.FEATURE_BLUETOOTH)) return Fact("This phone has no Bluetooth", false)
        return try {
            val on = ctx.getSystemService(BluetoothManager::class.java)?.adapter?.isEnabled == true
            Fact(if (on) "Radio is on" else "Radio is off")
        } catch (e: SecurityException) { Fact("Radio present") }
    }

    fun nfc(): Fact {
        val a = NfcAdapter.getDefaultAdapter(ctx) ?: return Fact("This phone has no NFC", false)
        return Fact(if (a.isEnabled) "Reader is on" else "Reader is switched off in Settings")
    }

    fun usb(): Fact {
        if (!pm.hasSystemFeature(PackageManager.FEATURE_USB_HOST)) return Fact("This phone cannot host USB devices", false)
        val list = ctx.getSystemService(UsbManager::class.java)?.deviceList?.values.orEmpty()
        if (list.isEmpty()) return Fact("Nothing plugged in. Plug in a memory stick and test again.")
        return Fact(list.joinToString(", ") { it.productName ?: it.deviceName })
    }

    fun biometric(): Fact {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return Fact("Android 9 and older do not say", false)
        val bm = ctx.getSystemService(BiometricManager::class.java) ?: return Fact("Not offered on this phone", false)
        val r = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) bm.canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_WEAK) else @Suppress("DEPRECATION") bm.canAuthenticate()
        return when (r) {
            BiometricManager.BIOMETRIC_SUCCESS -> Fact("Set up and available")
            BiometricManager.BIOMETRIC_ERROR_NONE_ENROLLED -> Fact("Sensor present, nothing enrolled yet")
            BiometricManager.BIOMETRIC_ERROR_NO_HARDWARE -> Fact("This phone has no fingerprint or face sensor", false)
            else -> Fact("Sensor present, not available right now")
        }
    }
}
