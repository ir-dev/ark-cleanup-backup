/* The care tools' numbers: what the speaker clean plays and how the microphone test decides.
 * The same values as pwa-app/app/js/care.js. No Android classes; the app's audio code reads these. */
package co.immanuel.arkcleanup.core

import kotlin.math.log10
import kotlin.math.max
import kotlin.math.roundToInt
import kotlin.math.sqrt

/** One step of the speaker clean: seconds, start pitch, end pitch (Hz). */
class ToneStep(val seconds: Int, val fromHz: Double, val toHz: Double)

/** A steady low note, then sweeps that reach the higher resonances. */
val SPEAKER_PROGRAM = listOf(
    ToneStep(6, 165.0, 165.0), ToneStep(5, 120.0, 420.0), ToneStep(6, 165.0, 165.0),
    ToneStep(5, 420.0, 120.0), ToneStep(4, 165.0, 165.0), ToneStep(4, 100.0, 800.0),
)
val SPEAKER_SECONDS = SPEAKER_PROGRAM.sumOf { it.seconds }

/** The pitch at `t` seconds into the programme: an exponential glide inside each step. */
fun speakerHz(t: Double): Double {
    var start = 0.0
    for (s in SPEAKER_PROGRAM) {
        if (t < start + s.seconds) {
            if (s.fromHz == s.toHz) return s.fromHz
            return s.fromHz * Math.pow(s.toHz / s.fromHz, (t - start) / s.seconds)
        }
        start += s.seconds
    }
    return SPEAKER_PROGRAM.last().toHz
}

/** Loudness in decibels relative to full scale, from one block of samples in -1..1 (-100 for silence). */
fun levelDb(samples: FloatArray, count: Int = samples.size): Double {
    var sum = 0.0
    for (i in 0 until count) sum += samples[i] * samples[i]
    val rms = sqrt(sum / max(count, 1))
    return if (rms > 0) max(-100.0, 20 * log10(rms)) else -100.0
}

class Heard(val heard: Boolean, val gain: Int)

/** Did the microphone hear the tone? Compares the tone's loudness with the room before it. */
fun heardTone(quietDb: Double, toneDb: Double): Heard {
    val gain = toneDb - quietDb
    return Heard(gain >= 10, gain.roundToInt())
}

/** How strongly one pitch is present in a block of samples (Goertzel), in decibels. */
fun bandDb(samples: FloatArray, count: Int, sampleRate: Int, hz: Double): Double {
    val w = 2 * Math.PI * hz / sampleRate
    val coeff = 2 * Math.cos(w)
    var s1 = 0.0; var s2 = 0.0
    for (i in 0 until count) { val s0 = samples[i] + coeff * s1 - s2; s2 = s1; s1 = s0 }
    val power = s1 * s1 + s2 * s2 - coeff * s1 * s2
    val amp = sqrt(max(power, 0.0)) / max(count / 2.0, 1.0)
    return if (amp > 0) max(-120.0, 20 * log10(amp)) else -120.0
}
