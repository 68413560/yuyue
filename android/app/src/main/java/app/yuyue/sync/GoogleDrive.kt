package app.yuyue.sync

import android.accounts.Account
import android.app.Activity
import android.content.Context
import android.content.IntentSender
import android.util.Log
import com.google.android.gms.auth.api.identity.AuthorizationRequest
import com.google.android.gms.auth.api.identity.AuthorizationResult
import com.google.android.gms.auth.api.identity.Identity
import com.google.android.gms.common.ConnectionResult
import com.google.android.gms.common.GoogleApiAvailability
import com.google.android.gms.common.api.ApiException
import com.google.android.gms.common.api.CommonStatusCodes
import com.google.android.gms.common.api.Scope
import com.google.android.gms.tasks.Tasks
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.asRequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import org.json.JSONObject
import java.io.File
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException

/**
 * 同步 · Google Drive, as on Apple: the devices' files in the app's own hidden folder on the
 * reader's Drive (`appDataFolder`), which only 语阅 can see. Android asks the phone's Google
 * account for that one permission, in the system's own sheet; nothing about the account is kept
 * but its address, to show. 语阅's Android client sits in the same Google Cloud project as the
 * Apple one, so both see the same hidden folder.
 */
object DriveAuth {
    private const val TAG = "YuyueDriveAuth"
    const val SCOPE = "https://www.googleapis.com/auth/drive.appdata"
    const val EMAIL = "sync.drive.email"

    /** Documented GoogleSignInStatusCodes.SIGN_IN_CANCELLED (user dismissed the Google dialog). */
    internal const val STATUS_SIGN_IN_CANCELLED = 12501

    /** Google access tokens live 60 min; keep in-memory cache conservative so 401 refresh is rare. */
    private const val TOKEN_CACHE_TTL_MS = 45 * 60 * 1000L

    enum class ErrorKind {
        NOT_REGISTERED,
        PLAY_SERVICES_UNAVAILABLE,
        NETWORK,
        SIGN_IN_REQUIRED,
        OTHER,
    }

    class AuthError(val kind: ErrorKind, val statusCode: Int) : Exception("Google auth failed ($kind, status=$statusCode)")

    sealed interface Either {
        class Token(val value: String) : Either
        class Ask(val sender: IntentSender) : Either
    }

    sealed interface IntentOutcome {
        class Token(val value: String) : IntentOutcome
        data object Canceled : IntentOutcome
        class Failed(val error: AuthError) : IntentOutcome
    }

    private val cacheLock = Any()
    private var cachedTokenValue: String? = null
    private var cachedTokenEmail: String? = null
    private var cachedTokenExpiresAtMs: Long = 0L

    internal fun cacheToken(token: String, accountEmail: String? = null, nowMs: Long = System.currentTimeMillis()) {
        if (token.isBlank()) return
        synchronized(cacheLock) {
            cachedTokenValue = token
            if (!accountEmail.isNullOrBlank()) {
                cachedTokenEmail = accountEmail.trim()
            }
            cachedTokenExpiresAtMs = nowMs + TOKEN_CACHE_TTL_MS
        }
    }

    internal fun cachedToken(accountEmail: String? = null, nowMs: Long = System.currentTimeMillis()): String? =
        synchronized(cacheLock) {
            val tok = cachedTokenValue ?: return null
            if (nowMs >= cachedTokenExpiresAtMs) {
                cachedTokenValue = null
                cachedTokenEmail = null
                cachedTokenExpiresAtMs = 0L
                return null
            }
            val want = accountEmail?.trim().orEmpty()
            val held = cachedTokenEmail.orEmpty()
            if (want.isNotEmpty() && held.isNotEmpty() && !want.equals(held, ignoreCase = true)) {
                return null
            }
            tok
        }

    fun clearCachedToken() {
        synchronized(cacheLock) {
            cachedTokenValue = null
            cachedTokenEmail = null
            cachedTokenExpiresAtMs = 0L
        }
    }

    internal fun buildRequest(accountEmail: String? = null): AuthorizationRequest {
        val builder = AuthorizationRequest.builder().setRequestedScopes(listOf(Scope(SCOPE)))
        val email = accountEmail?.trim().orEmpty()
        if (email.isNotEmpty()) {
            builder.setAccount(Account(email, "com.google"))
        }
        return builder.build()
    }

    /**
     * Maps documented Google Play Services numeric status codes (`CommonStatusCodes` / `ConnectionResult`)
     * into typed error kinds; returns `null` when the user explicitly canceled the sheet.
     */
    internal fun classifyStatusCode(statusCode: Int): ErrorKind? = when (statusCode) {
        CommonStatusCodes.CANCELED, STATUS_SIGN_IN_CANCELLED -> null
        CommonStatusCodes.DEVELOPER_ERROR -> ErrorKind.NOT_REGISTERED
        CommonStatusCodes.NETWORK_ERROR, CommonStatusCodes.TIMEOUT -> ErrorKind.NETWORK
        ConnectionResult.SERVICE_MISSING,
        ConnectionResult.SERVICE_VERSION_UPDATE_REQUIRED,
        ConnectionResult.SERVICE_DISABLED,
        ConnectionResult.SERVICE_INVALID,
        ConnectionResult.SERVICE_UPDATING,
        CommonStatusCodes.API_NOT_CONNECTED,
        -> ErrorKind.PLAY_SERVICES_UNAVAILABLE
        CommonStatusCodes.SIGN_IN_REQUIRED -> ErrorKind.SIGN_IN_REQUIRED
        else -> ErrorKind.OTHER
    }

    internal fun classifyException(e: Throwable): AuthError {
        val root = (e as? ExecutionException)?.cause ?: e
        return when (root) {
            is AuthError -> root
            is ApiException -> AuthError(classifyStatusCode(root.statusCode) ?: ErrorKind.OTHER, root.statusCode)
            is TimeoutException -> AuthError(ErrorKind.NETWORK, CommonStatusCodes.TIMEOUT)
            else -> AuthError(ErrorKind.OTHER, CommonStatusCodes.ERROR)
        }
    }

    /** Parses Google Drive REST v3 structured JSON error responses (`error.errors[0].reason` & `error.message`). */
    internal fun parseDriveError(status: Int, body: String?): Exception {
        var reason: String? = null
        var serverMessage: String? = null
        if (!body.isNullOrBlank()) {
            val root = MiniJson.parse(body) as? Map<*, *>
            val err = root?.get("error") as? Map<*, *>
            if (err != null) {
                serverMessage = (err["message"] as? String)?.trim()?.ifEmpty { null }
                val errs = err["errors"] as? List<*>
                val firstErr = errs?.firstOrNull() as? Map<*, *>
                reason = (firstErr?.get("reason") as? String)?.trim()?.ifEmpty { null }
                    ?: (err["status"] as? String)?.trim()?.ifEmpty { null }
            }
        }
        if (status == 401 || reason == "authError" || reason == "insufficientPermissions") {
            clearCachedToken()
            return Sync.SignedOut()
        }
        return Sync.DriveError(status, reason, serverMessage)
    }

    /** Minimal RFC-8259 JSON parser so Drive error parsing runs identically on Android and host JVM tests. */
    private class MiniJson(private val src: String) {
        private var i = 0

        private fun skipWs() {
            while (i < src.length && src[i] in " \t\r\n") i++
        }

        private fun parseValue(): Any? {
            skipWs()
            if (i >= src.length) return null
            return when (src[i]) {
                '{' -> parseObject()
                '[' -> parseArray()
                '"' -> parseString()
                't' -> if (src.startsWith("true", i)) { i += 4; true } else null
                'f' -> if (src.startsWith("false", i)) { i += 5; false } else null
                'n' -> if (src.startsWith("null", i)) { i += 4; null } else null
                else -> parseNumber()
            }
        }

        private fun parseObject(): Map<String, Any?>? {
            i++ // '{'
            val out = LinkedHashMap<String, Any?>()
            skipWs()
            if (i < src.length && src[i] == '}') { i++; return out }
            while (i < src.length) {
                skipWs()
                if (i >= src.length || src[i] != '"') return null
                val key = parseString() ?: return null
                skipWs()
                if (i >= src.length || src[i] != ':') return null
                i++
                out[key] = parseValue()
                skipWs()
                if (i >= src.length) return null
                when (src[i]) {
                    ',' -> i++
                    '}' -> { i++; return out }
                    else -> return null
                }
            }
            return null
        }

        private fun parseArray(): List<Any?>? {
            i++ // '['
            val out = ArrayList<Any?>()
            skipWs()
            if (i < src.length && src[i] == ']') { i++; return out }
            while (i < src.length) {
                out.add(parseValue())
                skipWs()
                if (i >= src.length) return null
                when (src[i]) {
                    ',' -> i++
                    ']' -> { i++; return out }
                    else -> return null
                }
            }
            return null
        }

        private fun parseString(): String? {
            i++ // '"'
            val sb = StringBuilder()
            while (i < src.length) {
                val c = src[i++]
                when (c) {
                    '"' -> return sb.toString()
                    '\\' -> {
                        if (i >= src.length) return null
                        when (val esc = src[i++]) {
                            '"', '\\', '/' -> sb.append(esc)
                            'b' -> sb.append('\b')
                            'f' -> sb.append('\u000C')
                            'n' -> sb.append('\n')
                            'r' -> sb.append('\r')
                            't' -> sb.append('\t')
                            'u' -> {
                                if (i + 4 > src.length) return null
                                val code = src.substring(i, i + 4).toIntOrNull(16) ?: return null
                                sb.append(code.toChar())
                                i += 4
                            }
                            else -> sb.append(esc)
                        }
                    }
                    else -> sb.append(c)
                }
            }
            return null
        }

        private fun parseNumber(): Number? {
            val start = i
            while (i < src.length && src[i] in "0123456789+-.eE") i++
            if (i == start) return null
            val raw = src.substring(start, i)
            return raw.toLongOrNull() ?: raw.toDoubleOrNull()
        }

        companion object {
            fun parse(text: String): Any? = runCatching { MiniJson(text).parseValue() }.getOrNull()
        }
    }

    /** Asks for access: an access token straight away when already allowed, else what to show. */
    fun authorize(context: Context, done: (Result<Either>) -> Unit) {
        val gms = runCatching { GoogleApiAvailability.getInstance().isGooglePlayServicesAvailable(context) }
            .getOrDefault(ConnectionResult.SERVICE_MISSING)
        if (gms != ConnectionResult.SUCCESS) {
            val kind = classifyStatusCode(gms) ?: ErrorKind.PLAY_SERVICES_UNAVAILABLE
            done(Result.failure(AuthError(kind, gms)))
            return
        }
        Identity.getAuthorizationClient(context).authorize(buildRequest(null))
            .addOnSuccessListener { r ->
                runCatching { either(r) }
                    .onSuccess { e ->
                        if (e is Either.Token) cacheToken(e.value)
                        done(Result.success(e))
                    }
                    .onFailure {
                        Log.w(TAG, "DriveAuth.authorize empty token result", it)
                        done(Result.failure(classifyException(it)))
                    }
            }
            .addOnFailureListener {
                Log.w(TAG, "DriveAuth.authorize failed", it)
                done(Result.failure(classifyException(it)))
            }
    }

    /** Resolves the ActivityResult from Play Services' authorization sheet, surfacing real ApiException status codes. */
    fun resolveIntentResult(context: Context, resultCode: Int, data: android.content.Intent?): IntentOutcome {
        if (data != null) {
            return try {
                val authResult = Identity.getAuthorizationClient(context).getAuthorizationResultFromIntent(data)
                val tok = authResult.accessToken
                if (!tok.isNullOrBlank()) {
                    cacheToken(tok)
                    IntentOutcome.Token(tok)
                } else if (resultCode == Activity.RESULT_CANCELED) {
                    IntentOutcome.Canceled
                } else {
                    IntentOutcome.Failed(AuthError(ErrorKind.SIGN_IN_REQUIRED, CommonStatusCodes.SIGN_IN_REQUIRED))
                }
            } catch (e: ApiException) {
                Log.w(TAG, "DriveAuth.resolveIntentResult ApiException status=${e.statusCode}", e)
                val kind = classifyStatusCode(e.statusCode) ?: return IntentOutcome.Canceled
                IntentOutcome.Failed(AuthError(kind, e.statusCode))
            } catch (e: Exception) {
                Log.w(TAG, "DriveAuth.resolveIntentResult failed", e)
                IntentOutcome.Failed(classifyException(e))
            }
        }
        return if (resultCode == Activity.RESULT_CANCELED) {
            IntentOutcome.Canceled
        } else {
            IntentOutcome.Failed(AuthError(ErrorKind.OTHER, resultCode))
        }
    }

    /** After the system's sheet: the token it gave. */
    fun token(context: Context, data: android.content.Intent?): String =
        when (val outcome = resolveIntentResult(context, Activity.RESULT_OK, data)) {
            is IntentOutcome.Token -> outcome.value
            IntentOutcome.Canceled -> throw Sync.SignedOut()
            is IntentOutcome.Failed -> throw outcome.error
        }

    private fun either(r: AuthorizationResult): Either =
        r.pendingIntent?.takeIf { r.hasResolution() }?.let { Either.Ask(it.intentSender) }
            ?: Either.Token(r.accessToken ?: throw Sync.SignedOut())

    /** A token without asking, off the main thread; signed out when the reader must be asked again. */
    fun silentToken(context: Context, accountEmail: String? = null, forceRefresh: Boolean = false): String {
        if (!forceRefresh) {
            cachedToken(accountEmail)?.let { return it }
        }
        val result = try {
            Tasks.await(
                Identity.getAuthorizationClient(context).authorize(buildRequest(accountEmail)),
                30,
                TimeUnit.SECONDS,
            )
        } catch (e: Exception) {
            val root = (e as? ExecutionException)?.cause ?: e
            if (root is ApiException) {
                Log.w(TAG, "DriveAuth.silentToken ApiException status=${root.statusCode}", root)
                when (val kind = classifyStatusCode(root.statusCode)) {
                    null, ErrorKind.SIGN_IN_REQUIRED -> throw Sync.SignedOut()
                    else -> throw AuthError(kind, root.statusCode)
                }
            }
            if (root is TimeoutException) {
                throw AuthError(ErrorKind.NETWORK, CommonStatusCodes.TIMEOUT)
            }
            Log.w(TAG, "DriveAuth.silentToken failed", root)
            throw Sync.SignedOut()
        }
        return when (val e = either(result)) {
            is Either.Token -> {
                cacheToken(e.value, accountEmail)
                e.value
            }
            is Either.Ask -> throw Sync.SignedOut()
        }
    }
}

/** A folder on a sync service: file name → a tag that changes when the file does. */
interface SyncFolder {
    fun prepare()
    fun list(): Map<String, String>
    fun read(name: String): ByteArray
    fun write(name: String, data: ByteArray)
    fun upload(name: String, file: File)
    fun download(name: String, to: File)
}

class DriveFolder(
    private val context: Context,
    initialToken: String? = null,
    private val accountEmail: String? = null,
) : SyncFolder {
    private val http = OkHttpClient.Builder().connectTimeout(30, TimeUnit.SECONDS).readTimeout(600, TimeUnit.SECONDS).writeTimeout(600, TimeUnit.SECONDS).build()
    private var token: String? = initialToken
    private val ids = mutableMapOf<String, String>()

    override fun prepare() {
        if (token == null) {
            token = DriveAuth.silentToken(context, accountEmail)
        }
    }

    /** With the token; once more with a new one if Google says it has run out. */
    private fun send(build: () -> Request.Builder): Response {
        for (attempt in 0..1) {
            if (token == null || attempt > 0) {
                if (attempt > 0) DriveAuth.clearCachedToken()
                token = DriveAuth.silentToken(context, accountEmail, forceRefresh = attempt > 0)
            }
            val r = http.newCall(build().header("Authorization", "Bearer $token").build()).execute()
            if (r.code == 401 && attempt == 0) { r.close(); continue }
            if (r.code !in 200..299) {
                val errBody = runCatching { r.body?.string() }.getOrNull()
                r.close()
                throw DriveAuth.parseDriveError(r.code, errBody)
            }
            return r
        }
        DriveAuth.clearCachedToken()
        throw Sync.SignedOut()
    }

    override fun list(): Map<String, String> {
        val out = mutableMapOf<String, String>()
        val latestMod = mutableMapOf<String, String>()
        ids.clear()
        var page: String? = null
        do {
            val url = "$API?spaces=appDataFolder&pageSize=1000&fields=nextPageToken,files(id,name,md5Checksum,modifiedTime)" + (page?.let { "&pageToken=$it" } ?: "")
            val json = send { Request.Builder().url(url) }.use { JSONObject(it.body!!.string()) }
            val files = json.optJSONArray("files")
            for (i in 0 until (files?.length() ?: 0)) {
                val f = files!!.getJSONObject(i)
                val name = f.getString("name")
                val mod = f.optString("modifiedTime")
                val prevMod = latestMod[name]
                if (prevMod == null || mod >= prevMod) {
                    latestMod[name] = mod
                    ids[name] = f.getString("id")
                    out[name] = f.optString("md5Checksum").ifEmpty { mod.ifEmpty { f.getString("id") } }
                }
            }
            page = json.optString("nextPageToken").ifEmpty { null }
        } while (page != null)
        return out
    }

    private fun id(name: String): String {
        if (ids[name] == null) list()
        return ids[name] ?: throw Sync.Status(404)
    }

    override fun read(name: String): ByteArray = send { Request.Builder().url("$API/${id(name)}?alt=media") }.use { it.body!!.bytes() }

    override fun write(name: String, data: ByteArray) {
        val json = "application/json".toMediaType()
        ids[name]?.let { id ->
            send { Request.Builder().url("$UPLOAD/$id?uploadType=media").patch(data.toRequestBody(json)) }.close()
            return
        }
        // New: the name and the hidden folder, then the content, in one request.
        val body = MultipartBody.Builder().setType("multipart/related".toMediaType())
            .addPart(meta(name).toString().toRequestBody("application/json; charset=UTF-8".toMediaType()))
            .addPart(data.toRequestBody(json))
            .build()
        ids[name] = send { Request.Builder().url("$UPLOAD?uploadType=multipart&fields=id").post(body) }.use { JSONObject(it.body!!.string()).getString("id") }
    }

    /** 书文件: a resumable upload, the name and the hidden folder first when the file is new,
     *  then the content straight from disk. */
    override fun upload(name: String, file: File) {
        if (ids[name] == null) list()
        val type = type(name)
        val id = ids[name]
        val start = send {
            val b = Request.Builder().header("X-Upload-Content-Type", type)
            if (id != null) b.url("$UPLOAD/$id?uploadType=resumable").patch(ByteArray(0).toRequestBody(null))
            else b.url("$UPLOAD?uploadType=resumable&fields=id").post(meta(name).toString().toRequestBody("application/json; charset=UTF-8".toMediaType()))
        }
        val location = start.use { it.header("Location") } ?: throw Sync.DriveError(start.code, null, null)
        val made = http.newCall(Request.Builder().url(location).put(file.asRequestBody(type.toMediaType())).build()).execute()
        made.use {
            if (it.code !in 200..299) {
                val errBody = runCatching { it.body?.string() }.getOrNull()
                throw DriveAuth.parseDriveError(it.code, errBody)
            }
            runCatching { ids[name] = JSONObject(it.body!!.string()).getString("id") }
        }
    }

    override fun download(name: String, to: File) {
        send { Request.Builder().url("$API/${id(name)}?alt=media") }.use { r -> to.outputStream().use { out -> r.body!!.byteStream().copyTo(out) } }
    }

    /** The account's address, to show under 同步方式. */
    fun email(): String? = runCatching {
        send { Request.Builder().url("https://www.googleapis.com/drive/v3/about?fields=user(emailAddress)") }.use { JSONObject(it.body!!.string()).getJSONObject("user").optString("emailAddress").ifEmpty { null } }
    }.getOrNull()

    private fun meta(name: String) = JSONObject().put("name", name).put("parents", org.json.JSONArray().put("appDataFolder"))

    private fun type(name: String) = when (name.substringAfterLast('.').lowercase()) {
        "epub" -> "application/epub+zip"
        "pdf" -> "application/pdf"
        "txt" -> "text/plain"
        "json" -> "application/json"
        else -> "application/octet-stream"
    }

    companion object {
        private const val API = "https://www.googleapis.com/drive/v3/files"
        private const val UPLOAD = "https://www.googleapis.com/upload/drive/v3/files"
    }
}

