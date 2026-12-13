package app.yuyue.library

import android.content.Context
import android.content.SharedPreferences
import androidx.security.crypto.EncryptedSharedPreferences
import androidx.security.crypto.MasterKey
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors

/** API keys, tokens and passwords, as Apple's keychain keeps them: encrypted with a key the
 *  system's keystore holds, only on this device, never in a snapshot or a sync.
 *
 *  Warmed off the main thread on startup and mirrored in a thread-safe in-memory cache so
 *  Compose recompositions never stall on Keystore Binder IPC or AES decryption. */
object Keys {
    private val NULL_SENTINEL = Any()
    private val cache = ConcurrentHashMap<String, Any>()
    private val io = Executors.newSingleThreadExecutor { r ->
        Thread(r, "yuyue-keys").apply { isDaemon = true }
    }
    private lateinit var appContext: Context
    private val prefs: SharedPreferences by lazy {
        val master = MasterKey.Builder(appContext).setKeyScheme(MasterKey.KeyScheme.AES256_GCM).build()
        EncryptedSharedPreferences.create(
            appContext, "yuyue-keys", master,
            EncryptedSharedPreferences.PrefKeyEncryptionScheme.AES256_SIV,
            EncryptedSharedPreferences.PrefValueEncryptionScheme.AES256_GCM,
        )
    }

    internal val isReady: Boolean get() = ::appContext.isInitialized

    fun init(context: Context) {
        appContext = context.applicationContext
        // Pre-initialize Keystore + EncryptedSharedPreferences off the main thread during startup.
        io.execute {
            runCatching {
                val all = prefs.all
                for ((k, v) in all) {
                    if (v is String) cache[k] = v
                }
            }
        }
    }

    fun read(key: String): String? {
        cache[key]?.let { return if (it === NULL_SENTINEL) null else it as String }
        val loaded = prefs.getString(key, null)
        cache[key] = loaded ?: NULL_SENTINEL
        return loaded
    }

    fun write(key: String, value: String) {
        cache[key] = value
        io.execute {
            runCatching { prefs.edit().putString(key, value).apply() }
        }
    }

    fun delete(key: String) {
        cache[key] = NULL_SENTINEL
        io.execute {
            runCatching { prefs.edit().remove(key).apply() }
        }
    }
}
