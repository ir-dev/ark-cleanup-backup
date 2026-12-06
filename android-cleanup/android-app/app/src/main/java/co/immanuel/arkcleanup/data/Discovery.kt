/* ARK Cleanup for Android: finding the drive, and what the phone can tell about the Wi-Fi, the battery and the heat.
 *
 * Nothing here runs until the person taps Find my drive (or checks a remembered drive): the router at the gateway
 * address on two ports, then mDNS for 3 s. Never a sweep of the network (move-spec/SPEC.md "Finding"). The Wi-Fi
 * figures come without location: the Wi-Fi's name is never read.
 */
package co.immanuel.arkcleanup.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiInfo
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.PowerManager
import android.provider.DocumentsContract
import android.provider.Settings
import androidx.core.net.toUri
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.WifiFigures
import co.immanuel.arkcleanup.net.LanGuard
import java.io.File
import java.net.Inet4Address
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/** A drive that answered. */
class Found(val kind: String, val label: String, val host: String, val port: Int, val router: Boolean = false)

class Discovery(private val ctx: Context) {
    private val cm = ctx.getSystemService(ConnectivityManager::class.java)

    /** The Wi-Fi network, whether or not it reaches the internet. Null when the phone is not on Wi-Fi. */
    fun wifi(): Network? {
        @Suppress("DEPRECATION") val all = cm.allNetworks
        return all.firstOrNull { cm.getNetworkCapabilities(it)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true }
    }

    @Volatile private var processBound: Network? = null
    @Volatile private var bindProcess = false

    /**
     * While a move runs, the whole app is tied to the Wi-Fi network too: the FTPS library opens its encrypted data
     * connections itself (to the address the guard already checked), and this keeps those off mobile data as well.
     */
    fun holdProcessOnWifi(on: Boolean) {
        bindProcess = on
        if (on) wifi()?.let { if (cm.bindProcessToNetwork(it)) processBound = it }
        else { cm.bindProcessToNetwork(null); processBound = null }
    }

    /**
     * Every connection to a drive at home goes through this guard, tied to the Wi-Fi network. A server beyond home that
     * the person typed and accepted is reached through the same guard's "beyond" gate, over whatever network the phone
     * uses for the internet.
     */
    val guard = LanGuard(
        resolve = { name -> (wifi() ?: throw DriveGone()).getAllByName(name).toList() },
        bind = { s: Socket ->
            val n = wifi() ?: throw DriveGone()
            if (bindProcess && processBound != n && cm.bindProcessToNetwork(n)) processBound = n
            n.bindSocket(s)
        },
    )

    /** The router's address: the Wi-Fi network's default gateway. */
    fun gateway(): String? {
        val n = wifi() ?: return null
        val lp: LinkProperties = cm.getLinkProperties(n) ?: return null
        return lp.routes.firstOrNull { it.isDefaultRoute && it.gateway is Inet4Address }?.gateway?.hostAddress
            ?: lp.routes.firstOrNull { it.isDefaultRoute && it.gateway != null && !it.gateway!!.isAnyLocalAddress }?.gateway?.hostAddress
    }

    /** Find my drive: the router on ports 445 and 21 (1.5 s each), then mDNS _smb._tcp and _ftp._tcp for 3 s. */
    fun find(): List<Found> {
        val out = ArrayList<Found>()
        val gw = gateway()
        var smb = false
        var ftp = false
        val probes = if (gw == null) emptyList() else listOf(
            thread { smb = guard.open(gw, 445, 1500) },
            thread { ftp = guard.open(gw, 21, 1500) },
        )
        val mdns = browse(listOf("_smb._tcp.", "_ftp._tcp."), 3000)
        probes.forEach { it.join(4000) }
        if (gw != null && smb) out.add(Found("smb", "Your router ($gw)", gw, 445, true))
        if (gw != null && ftp) out.add(Found("ftp", "Your router ($gw), FTP", gw, 21, true))
        for (m in mdns) if (out.none { it.host == m.host && it.kind == m.kind }) out.add(m)
        return out
    }

    /** Devices announcing a service on the Wi-Fi, through Android's own mDNS (NsdManager; no multicast permission). */
    private fun browse(types: List<String>, ms: Long): List<Found> {
        val nsd = ctx.getSystemService(NsdManager::class.java) ?: return emptyList()
        val seen = java.util.Collections.synchronizedList(ArrayList<Pair<String, NsdServiceInfo>>())
        val listeners = types.map { type ->
            object : NsdManager.DiscoveryListener {
                override fun onServiceFound(info: NsdServiceInfo) { seen.add(type to info) }
                override fun onStartDiscoveryFailed(serviceType: String?, errorCode: Int) {}
                override fun onStopDiscoveryFailed(serviceType: String?, errorCode: Int) {}
                override fun onDiscoveryStarted(serviceType: String?) {}
                override fun onDiscoveryStopped(serviceType: String?) {}
                override fun onServiceLost(info: NsdServiceInfo?) {}
            }.also { l -> try { nsd.discoverServices(type, NsdManager.PROTOCOL_DNS_SD, l) } catch (e: Exception) { } }
        }
        Thread.sleep(ms)
        listeners.forEach { try { nsd.stopServiceDiscovery(it) } catch (e: Exception) { } }
        val out = ArrayList<Found>()
        for ((type, info) in seen.toList().distinctBy { it.second.serviceName + it.first }.take(8)) {
            val r = resolve(nsd, info) ?: continue
            @Suppress("DEPRECATION") val host = r.host?.hostAddress ?: continue
            try { guard.check(host) } catch (e: Exception) { continue }   // announced from outside the home network: ignored
            val kind = if (type.startsWith("_ftp")) "ftp" else "smb"
            out.add(Found(kind, r.serviceName + (if (kind == "ftp") ", FTP" else ""), host, if (r.port > 0) r.port else if (kind == "ftp") 21 else 445))
        }
        return out
    }

    @Suppress("DEPRECATION")
    private fun resolve(nsd: NsdManager, info: NsdServiceInfo): NsdServiceInfo? {
        val done = CountDownLatch(1)
        var got: NsdServiceInfo? = null
        try {
            nsd.resolveService(info, object : NsdManager.ResolveListener {
                override fun onResolveFailed(serviceInfo: NsdServiceInfo?, errorCode: Int) { done.countDown() }
                override fun onServiceResolved(serviceInfo: NsdServiceInfo?) { got = serviceInfo; done.countDown() }
            })
        } catch (e: Exception) { return null }
        done.await(1500, TimeUnit.MILLISECONDS)
        return got
    }

    /** Signal, link speed and band, for "what's slowing this down". Android 12+: from the network itself; 8–11: WifiManager. */
    fun wifiFigures(): WifiFigures? {
        val n = wifi() ?: return null
        val (rssi, link, freq) = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val info = cm.getNetworkCapabilities(n)?.transportInfo as? WifiInfo ?: return null
            Triple(info.rssi, info.linkSpeed, info.frequency)
        } else {
            val wm = ctx.applicationContext.getSystemService(WifiManager::class.java) ?: return null
            @Suppress("DEPRECATION") val info = wm.connectionInfo ?: return null
            Triple(info.rssi, info.linkSpeed, info.frequency)
        }
        val band = when (freq) { in 2400..2500 -> "2.4"; in 4900..5899 -> "5"; in 5925..7125 -> "6"; else -> null }
        return WifiFigures(rssi.takeIf { it in -126..0 }, link.takeIf { it > 0 }, band)
    }

    /** Battery level and whether it is charging. */
    fun battery(): Pair<Int?, Boolean?> {
        val bm = ctx.getSystemService(BatteryManager::class.java) ?: return null to null
        val pct = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY).takeIf { it in 0..100 }
        return pct to bm.isCharging
    }

    /** The phone says it is getting hot (Android 10+). */
    fun hot(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return false
        return (ctx.getSystemService(PowerManager::class.java)?.currentThermalStatus ?: 0) >= PowerManager.THERMAL_STATUS_MODERATE
    }

    /** Battery saver is on. */
    fun saver(): Boolean = ctx.getSystemService(PowerManager::class.java)?.isPowerSaveMode == true

    /** The phone is on a network that counts the data (mobile data, or a Wi-Fi marked as metered). */
    fun metered(): Boolean = cm.isActiveNetworkMetered

    /**
     * What an automatic backup asks before and during a run (MoveCore.autoMayRun): charger, battery, battery saver,
     * heat, and the network this drive needs. A drive at home needs the Wi-Fi; a cloud or a server beyond home needs
     * the internet.
     */
    fun conditions(rec: DriveRec): MoveCore.Auto {
        val (pct, charging) = battery()
        val online: Boolean
        val metered: Boolean
        if (rec.home) {
            val w = wifi()
            online = w != null
            metered = w != null && cm.getNetworkCapabilities(w)?.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED) != true
        } else {
            online = cm.activeNetwork?.let { cm.getNetworkCapabilities(it) }?.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) == true
            metered = cm.isActiveNetworkMetered
        }
        return MoveCore.Auto(charging = charging, battery = pct, saver = saver(), hot = hot(), online = online, metered = metered)
    }

    /** The name the person gave the phone, else its model (SPEC.md "Device name"). */
    fun deviceName(): String = Settings.Global.getString(ctx.contentResolver, Settings.Global.DEVICE_NAME)?.takeIf { it.isNotBlank() } ?: Build.MODEL

    /**
     * The path remote_path gets (SPEC.md "relative"): below the storage volume (DCIM/Camera/x.mp4); on any other
     * volume Other/<volume label>/<rest>. A document from Android's picker uses its own id ("primary:Download/x").
     */
    fun relative(source: String, display: String, storage: Storage): String {
        if (source.startsWith("content://")) {
            val id = try { DocumentsContract.getDocumentId(source.toUri()) } catch (e: Exception) { "" }
            if (':' in id) {
                val vol = id.substringBefore(':')
                val rest = id.substringAfter(':')
                return if (vol == "primary") rest else "Other/$vol/$rest"
            }
            return "Other/Picked/" + display.substringAfterLast('/')
        }
        for (v in storage.volumes().sortedByDescending { it.dir.path.length }) {
            val root = v.dir.path.trimEnd('/') + "/"
            if (source.startsWith(root)) return if (v.primary) source.substring(root.length) else "Other/${v.name}/${source.substring(root.length)}"
        }
        return "Other/" + source.trimStart('/')
    }

    /** USB drives plugged into the phone (not its own storage). */
    fun usbDrives(storage: Storage): List<Volume> = storage.volumes().filter { !it.primary && it.dir.isDirectory && File(it.dir.path).canWrite() }
}
