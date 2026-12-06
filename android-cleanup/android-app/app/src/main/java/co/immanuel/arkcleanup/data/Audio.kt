/* Sound for the care tools: the speaker-clean tone, short test beeps, and a microphone level meter.
 * The microphone is only listened to; nothing is recorded or kept.
 */
package co.immanuel.arkcleanup.data

import android.annotation.SuppressLint
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.AudioTrack
import android.media.MediaRecorder
import android.os.Handler
import android.os.Looper
import co.immanuel.arkcleanup.core.Heard
import co.immanuel.arkcleanup.core.bandDb
import co.immanuel.arkcleanup.core.heardTone
import co.immanuel.arkcleanup.core.levelDb
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlin.coroutines.resume
import kotlin.math.PI
import kotlin.math.min
import kotlin.math.sin

private const val RATE = 44100
private val main = Handler(Looper.getMainLooper())

/** Plays a sine tone whose pitch may change over time. One use: call play() once. */
class TonePlayer {
    @Volatile private var stopped = false
    private var thread: Thread? = null

    /**
     * hzAt(t) gives the pitch t seconds in. onTick(elapsed) is called about ten times a second and
     * onDone(finished) once, with false when it was stopped early. Both arrive on the main thread.
     */
    fun play(seconds: Double, volume: Float, hzAt: (Double) -> Double, onTick: ((Double) -> Unit)? = null, onDone: ((Boolean) -> Unit)? = null) {
        val t = Thread {
            var finished = false
            var track: AudioTrack? = null
            try {
                val block = RATE / 10
                val minBuf = AudioTrack.getMinBufferSize(RATE, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT)
                track = AudioTrack.Builder()
                    .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                    .setAudioFormat(AudioFormat.Builder().setSampleRate(RATE).setEncoding(AudioFormat.ENCODING_PCM_16BIT).setChannelMask(AudioFormat.CHANNEL_OUT_MONO).build())
                    .setBufferSizeInBytes(maxOf(minBuf, block * 4)).setTransferMode(AudioTrack.MODE_STREAM).build()
                track.play()
                val total = (seconds * RATE).toLong()
                val fade = min(RATE / 5L, total / 2).coerceAtLeast(1)
                val buf = ShortArray(block)
                var phase = 0.0
                var n = 0L
                while (n < total && !stopped) {
                    val len = min(block.toLong(), total - n).toInt()
                    for (i in 0 until len) {
                        val at = n + i
                        phase += 2 * PI * hzAt(at.toDouble() / RATE) / RATE
                        if (phase > 2 * PI) phase -= 2 * PI
                        val env = min(1.0, min(at.toDouble() / fade, (total - at).toDouble() / fade))
                        buf[i] = (sin(phase) * env * volume * Short.MAX_VALUE).toInt().toShort()
                    }
                    track.write(buf, 0, len)
                    n += len
                    val elapsed = n.toDouble() / RATE
                    if (onTick != null) main.post { if (!stopped) onTick(elapsed) }
                }
                finished = !stopped
                if (finished) Thread.sleep(150)   // let the last buffer play out
            } catch (e: Exception) {
                finished = false
            } finally {
                try { track?.stop() } catch (e: Exception) { /* never started */ }
                track?.release()
                val wasStopped = stopped
                stopped = true
                if (onDone != null) main.post { onDone(finished && !wasStopped) }
            }
        }
        thread = t
        t.start()
    }

    fun stop() { stopped = true }
}

/** A short beep through the speaker; returns when it has ended. */
suspend fun beep(hz: Double, seconds: Double, volume: Float = 0.6f) = suspendCancellableCoroutine { cont ->
    val p = TonePlayer()
    cont.invokeOnCancellation { p.stop() }
    p.play(seconds, volume, { hz }, null) { if (cont.isActive) cont.resume(Unit) }
}

/** Listens to the microphone and reports how loud it is. The caller must hold the microphone permission. */
class MicMeter(private val onLevel: (Double) -> Unit) {
    @Volatile private var running = false
    private var record: AudioRecord? = null
    private val latest = FloatArray(4096)
    @Volatile private var latestCount = 0

    @SuppressLint("MissingPermission")
    fun start(): Boolean {
        val minBuf = AudioRecord.getMinBufferSize(RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        if (minBuf <= 0) return false
        val rec = try {
            AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION, RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, maxOf(minBuf, 16384))
        } catch (e: Exception) { return false }
        if (rec.state != AudioRecord.STATE_INITIALIZED) { rec.release(); return false }
        record = rec
        running = true
        Thread {
            val buf = ShortArray(4096)
            val f = FloatArray(4096)
            try {
                rec.startRecording()
                while (running) {
                    val n = rec.read(buf, 0, buf.size)
                    if (n <= 0) continue
                    for (i in 0 until n) f[i] = buf[i] / 32768f
                    synchronized(latest) { System.arraycopy(f, 0, latest, 0, n); latestCount = n }
                    val db = levelDb(f, n)
                    main.post { if (running) onLevel(db) }
                }
            } catch (e: Exception) {
                // the microphone was taken away (a phone call, the permission withdrawn)
            } finally {
                try { rec.stop() } catch (e: Exception) { /* never started */ }
                rec.release()
            }
        }.start()
        return true
    }

    fun stop() { running = false; record = null }

    private fun band(hz: Double): Double = synchronized(latest) { bandDb(latest, latestCount, RATE, hz) }

    /** Measures the room, plays a 1 kHz tone through the speaker and measures again at that pitch. */
    suspend fun toneTest(): Heard {
        delay(400)
        val quiet = band(1000.0)
        var loud = quiet
        coroutineScope {
            val playing = launch { beep(1000.0, 1.2) }
            delay(700)
            loud = band(1000.0)
            playing.join()
        }
        return heardTone(quiet, loud)
    }
}
