/* The person's browser comes back here after a cloud sign-in (OneDrive, Dropbox). This screen shows nothing: it hands
 * the answer to MainActivity, on top of the task again (which closes the browser tab), and is gone. Whether the answer
 * is the one ARK Cleanup was waiting for is decided there (data/Clouds.kt: the `state` must match).
 */
package co.immanuel.arkcleanup.ui

import android.app.Activity
import android.content.Intent
import android.os.Bundle

class OAuthReturnActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val back = intent?.data
        if (back != null) startActivity(Intent(this, MainActivity::class.java).setData(back).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP))
        finish()
    }
}
