package app.yuyue.sync

import com.google.android.gms.common.ConnectionResult
import com.google.android.gms.common.api.CommonStatusCodes
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class GoogleDriveTest {

    @After
    fun tearDown() {
        DriveAuth.clearCachedToken()
    }

    @Test
    fun classifyStatusCodeMapsDocumentedPlayServicesCodes() {
        assertNull(DriveAuth.classifyStatusCode(CommonStatusCodes.CANCELED))
        assertNull(DriveAuth.classifyStatusCode(DriveAuth.STATUS_SIGN_IN_CANCELLED))
        assertEquals(DriveAuth.ErrorKind.NOT_REGISTERED, DriveAuth.classifyStatusCode(CommonStatusCodes.DEVELOPER_ERROR))
        assertEquals(DriveAuth.ErrorKind.NETWORK, DriveAuth.classifyStatusCode(CommonStatusCodes.NETWORK_ERROR))
        assertEquals(DriveAuth.ErrorKind.NETWORK, DriveAuth.classifyStatusCode(CommonStatusCodes.TIMEOUT))
        assertEquals(DriveAuth.ErrorKind.PLAY_SERVICES_UNAVAILABLE, DriveAuth.classifyStatusCode(ConnectionResult.SERVICE_MISSING))
        assertEquals(DriveAuth.ErrorKind.PLAY_SERVICES_UNAVAILABLE, DriveAuth.classifyStatusCode(ConnectionResult.SERVICE_VERSION_UPDATE_REQUIRED))
        assertEquals(DriveAuth.ErrorKind.PLAY_SERVICES_UNAVAILABLE, DriveAuth.classifyStatusCode(ConnectionResult.SERVICE_DISABLED))
        assertEquals(DriveAuth.ErrorKind.PLAY_SERVICES_UNAVAILABLE, DriveAuth.classifyStatusCode(ConnectionResult.SERVICE_INVALID))
        assertEquals(DriveAuth.ErrorKind.PLAY_SERVICES_UNAVAILABLE, DriveAuth.classifyStatusCode(CommonStatusCodes.API_NOT_CONNECTED))
        assertEquals(DriveAuth.ErrorKind.SIGN_IN_REQUIRED, DriveAuth.classifyStatusCode(CommonStatusCodes.SIGN_IN_REQUIRED))
        assertEquals(DriveAuth.ErrorKind.OTHER, DriveAuth.classifyStatusCode(CommonStatusCodes.INTERNAL_ERROR))
    }

    @Test
    fun tokenCacheRespectsTtlAccountEmailAndClear() {
        val t0 = 1_000_000L
        DriveAuth.cacheToken("tok-a", "alice@example.com", nowMs = t0)
        assertEquals("tok-a", DriveAuth.cachedToken("alice@example.com", nowMs = t0 + 10_000L))
        assertEquals("tok-a", DriveAuth.cachedToken("ALICE@EXAMPLE.COM", nowMs = t0 + 10_000L))
        assertNull(DriveAuth.cachedToken("bob@example.com", nowMs = t0 + 10_000L))
        assertNull(DriveAuth.cachedToken("alice@example.com", nowMs = t0 + 60 * 60 * 1000L))

        DriveAuth.cacheToken("tok-b", "bob@example.com", nowMs = t0)
        DriveAuth.clearCachedToken()
        assertNull(DriveAuth.cachedToken("bob@example.com", nowMs = t0 + 1_000L))
    }

    @Test
    fun parseDriveErrorDistinguishesAuthQuotaApiDisabledAndPassthrough() {
        DriveAuth.cacheToken("tok-auth", "user@example.com")
        val unauth = DriveAuth.parseDriveError(
            403,
            """{"error":{"code":403,"message":"Insufficient Permission","errors":[{"reason":"insufficientPermissions"}]}}""",
        )
        assertTrue(unauth is Sync.SignedOut)
        assertNull(DriveAuth.cachedToken("user@example.com"))

        val quota = DriveAuth.parseDriveError(
            403,
            """{"error":{"code":403,"message":"The user's Drive storage quota has been exceeded.","errors":[{"reason":"storageQuotaExceeded"}]}}""",
        )
        assertTrue(quota is Sync.DriveError)
        assertEquals("storageQuotaExceeded", (quota as Sync.DriveError).reason)

        val disabled = DriveAuth.parseDriveError(
            403,
            """{"error":{"code":403,"message":"Google Drive API has not been used in project 123","errors":[{"reason":"accessNotConfigured"}]}}""",
        )
        assertTrue(disabled is Sync.DriveError)
        assertEquals("accessNotConfigured", (disabled as Sync.DriveError).reason)
        assertNotNull(disabled.serverMessage)

        val unknown = DriveAuth.parseDriveError(500, "not-json")
        assertTrue(unknown is Sync.DriveError)
        assertEquals(500, (unknown as Sync.DriveError).status)
        assertNull(unknown.reason)
        assertNull(unknown.serverMessage)
    }

    @Test
    fun syncMessagesAndReauthClassificationStayStructured() {
        assertTrue(Sync.isReauthError(Sync.SignedOut()))
        assertTrue(Sync.isReauthError(DriveAuth.AuthError(DriveAuth.ErrorKind.SIGN_IN_REQUIRED, CommonStatusCodes.SIGN_IN_REQUIRED)))
        assertFalse(Sync.isReauthError(DriveAuth.AuthError(DriveAuth.ErrorKind.NETWORK, CommonStatusCodes.NETWORK_ERROR)))
        assertFalse(Sync.isReauthError(DriveAuth.AuthError(DriveAuth.ErrorKind.NOT_REGISTERED, CommonStatusCodes.DEVELOPER_ERROR)))

        val devErrMsg = Sync.message(DriveAuth.AuthError(DriveAuth.ErrorKind.NOT_REGISTERED, CommonStatusCodes.DEVELOPER_ERROR))
        assertTrue(devErrMsg.contains("10"))

        val quotaMsg = Sync.message(Sync.DriveError(403, "storageQuotaExceeded", "Quota exceeded"))
        assertTrue(quotaMsg.contains("空间"))

        val passthroughMsg = Sync.message(Sync.DriveError(403, "domainPolicy", "Organization policy blocks appDataFolder"))
        assertTrue(passthroughMsg.contains("Organization policy blocks appDataFolder"))
    }
}
