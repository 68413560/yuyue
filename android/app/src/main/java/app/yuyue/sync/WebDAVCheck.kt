package app.yuyue.sync

import app.yuyue.library.Library
import app.yuyue.t
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.Credentials
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import java.net.ConnectException
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URLEncoder
import java.net.UnknownHostException
import java.util.Calendar
import java.util.UUID
import java.util.concurrent.TimeUnit

enum class WebDAVMethod {
    OPTIONS,
    PROPFIND,
    MKCOL,
    GET,
    PUT,
    DELETE,
}

/**
 * 4-step WebDAV diagnostic matching Apple's `WebDAVCheck.swift` and Windows' `WebDavCheckService.cs`:
 * 1) Reachability (`OPTIONS`)
 * 2) Encryption & TLS certificate (warns on plain `http://`, exposes SHA-256 TOFU confirmation on untrusted HTTPS)
 * 3) WebDAV endpoint & credentials (`PROPFIND Depth: 0`)
 * 4) Folder creation & write/delete probe (`MKCOL` + `405` disambiguation via `PROPFIND Depth: 0` + `PUT` + `DELETE`)
 */
data class WebDAVCheck(
    val steps: List<Step> = defaultSteps(),
    val fixAfter: Int? = null,
    val fix: Fix? = null,
    val finishedMs: Long? = null,
    val tookMs: Long = 0L,
) {
    enum class Mark { OK, WARN, BAD, UNTESTED, RUNNING }

    data class Step(
        val id: Int,
        val title: String,
        val note: String = "",
        val mark: Mark = Mark.UNTESTED,
        val code: Boolean = false,
    )

    data class Fix(
        val headline: String,
        val before: String,
        val path: String? = null,
        val after: String = "",
        val link: String? = null,
        val url: String? = null,
        val serverDetail: String? = null,
        val untrustedCert: CertInfo? = null,
    )

    val passed: Boolean
        get() = finishedMs != null && steps.none { it.mark == Mark.BAD }

    val failed: Boolean
        get() = steps.any { it.mark == Mark.BAD }

    val summary: String
        get() {
            if (finishedMs == null) return t("正在检查…")
            val seconds = String.format(java.util.Locale.US, "%.1f", tookMs / 1000.0)
            return t("刚刚 · 用时 %@ 秒", seconds)
        }

    companion object {
        private val probeBaseHttp = OkHttpClient.Builder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(20, TimeUnit.SECONDS)
            .writeTimeout(20, TimeUnit.SECONDS)
            .build()

        private fun defaultSteps(): List<Step> = listOf(
            Step(0, t("服务器连接")),
            Step(1, t("证书有效")),
            Step(2, t("账号验证")),
            Step(3, t("目录读写权限")),
        )

        private fun enc(s: String) = URLEncoder.encode(s, "UTF-8").replace("+", "%20")

        suspend fun run(
            account: Sync.WebDAVAccount,
            update: (WebDAVCheck) -> Unit = {},
        ): WebDAVCheck {
            var state = WebDAVCheck()
            val startedNs = System.nanoTime()

            fun elapsedMs(fromNs: Long): Long = ((System.nanoTime() - fromNs) / 1_000_000L).coerceAtLeast(1L)

            fun emit(next: WebDAVCheck) {
                state = next
                update(next)
            }

            fun done(cur: WebDAVCheck): WebDAVCheck {
                val finished = cur.copy(
                    finishedMs = System.currentTimeMillis(),
                    tookMs = elapsedMs(startedNs),
                )
                emit(finished)
                return finished
            }

            fun stop(
                at: Int,
                title: String,
                note: String,
                code: Boolean = false,
                fix: Fix,
            ): WebDAVCheck {
                val updated = state.steps.mapIndexed { i, step ->
                    when {
                        i == at -> step.copy(title = title, note = note, mark = Mark.BAD, code = code)
                        i > at -> step.copy(
                            note = when (at) {
                                0 -> t("跳过（需先连接服务器）")
                                2 -> t("跳过（需先验证账号）")
                                else -> t("未检测")
                            },
                            mark = Mark.UNTESTED,
                        )
                        else -> step
                    }
                }
                return done(state.copy(steps = updated, fixAfter = at, fix = fix))
            }

            val trimmedUrl = account.url.trim()
            val normalizedUrl = if (trimmedUrl.endsWith("/")) trimmedUrl else "$trimmedUrl/"
            val uri = runCatching { URI(normalizedUrl) }.getOrNull()
            val scheme = uri?.scheme?.lowercase()
            val host = uri?.host?.takeIf { it.isNotEmpty() }
            if (uri == null || (scheme != "http" && scheme != "https") || host == null) {
                return stop(
                    at = 0,
                    title = t("地址格式有误"),
                    note = "",
                    fix = Fix(
                        headline = t("请填写完整的 http:// 或 https:// 地址。"),
                        before = t("坚果云填 "),
                        path = "https://dav.jianguoyun.com/dav/",
                        after = t("；OpenList / AList 填到具体网盘路径，如 http://地址:5244/dav/百度网盘/。"),
                    ),
                )
            }

            val hostPort = PinnedTls.canonicalHostPort(normalizedUrl) ?: host
            val jianguo = host.contains("jianguoyun", ignoreCase = true)
            val baseNoSlash = normalizedUrl.trimEnd('/')
            val segments = account.folder.split('/').filter { it.isNotEmpty() }
            val dirUrl = if (segments.isEmpty()) "$baseNoSlash/" else "$baseNoSlash/${segments.joinToString("/") { enc(it) }}/"

            val (client, observer) = PinnedTls.probingClient(probeBaseHttp, normalizedUrl, account.pinnedCert)

            fun req(url: String, method: String, body: RequestBody? = null, includeAuth: Boolean = true): Request {
                val b = Request.Builder()
                    .url(url)
                    .method(method, body)
                    .header("Cache-Control", "no-cache")
                if (includeAuth && account.user.isNotEmpty()) {
                    b.header("Authorization", Credentials.basic(account.user, account.password))
                }
                return b.build()
            }

            // Step 0 & 1: Reachability + TLS certificate
            emit(state.copy(steps = state.steps.mapIndexed { i, s -> if (i == 0) s.copy(mark = Mark.RUNNING) else s }))
            val t0 = System.nanoTime()
            try {
                withContext(Dispatchers.IO) {
                    client.newCall(req(normalizedUrl, "OPTIONS", includeAuth = false)).execute().close()
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                val sslKind = PinnedTls.classifySslFailure(e)
                if (sslKind != null) {
                    val reachMs = elapsedMs(t0)
                    state = state.copy(
                        steps = state.steps.mapIndexed { i, s ->
                            if (i == 0) s.copy(mark = Mark.OK, note = "$reachMs ms") else s
                        },
                    )
                    val leafInfo = observer.observedLeaf?.let { PinnedTls.certInfo(it, hostPort, sslKind) }
                    val hadPinForHost = account.pinnedCert?.hostPort?.equals(hostPort, ignoreCase = true) == true
                    val (stepTitle, stepNote) = when (sslKind) {
                        CertFailureKind.EXPIRED -> t("证书已过期") to t("已过期")
                        CertFailureKind.NOT_YET_VALID -> t("证书尚未生效") to t("未生效")
                        CertFailureKind.HOSTNAME_MISMATCH -> t("证书域名不匹配") to host
                        CertFailureKind.UNTRUSTED -> if (hadPinForHost) {
                            t("服务器证书已变更") to t("指纹不一致")
                        } else {
                            t("证书不受信任") to t("自签名或未知机构")
                        }
                    }
                    val headline = if (hadPinForHost) {
                        t("此服务器的证书与之前信任的证书不一致。")
                    } else {
                        t("此服务器的 HTTPS 证书不受系统信任。")
                    }
                    val before = if (leafInfo != null) {
                        t("若这是你自己部署的内网服务，核对下方 SHA-256 指纹后，可以仅对 %@ 信任这张证书；以后证书更换时会再次拦截确认。", hostPort)
                    } else {
                        t("自建服务建议配置受信任证书（如 Let's Encrypt），或在局域网使用 http:// 地址。")
                    }
                    return stop(
                        at = 1,
                        title = stepTitle,
                        note = stepNote,
                        fix = Fix(
                            headline = headline,
                            before = before,
                            untrustedCert = leafInfo,
                        ),
                    )
                }

                val (title, note, headline) = when (e) {
                    is UnknownHostException -> Triple(t("无法解析服务器地址"), host, t("请检查地址拼写与网络连接。"))
                    is SocketTimeoutException -> Triple(t("无法连接服务器"), t("连接超时"), t("服务器未响应，请检查地址、端口和防火墙设置。"))
                    is ConnectException -> Triple(t("无法连接服务器"), t("连接被拒绝"), t("请确认服务已启动，且地址与端口填写正确。"))
                    else -> Triple(t("无法连接服务器"), "", t("请检查服务器地址与网络连接。"))
                }
                return stop(
                    at = 0,
                    title = title,
                    note = note,
                    fix = Fix(
                        headline = headline,
                        before = t("坚果云填 "),
                        path = "https://dav.jianguoyun.com/dav/",
                        after = t("；局域网服务支持 http://（如 OpenList 填 http://地址:5244/dav/网盘名/），外网访问请填写公网可达的地址。"),
                        serverDetail = if (e !is UnknownHostException && e !is SocketTimeoutException && e !is ConnectException) {
                            Library.message(e)
                        } else {
                            null
                        },
                    ),
                )
            }

            val reachMs = elapsedMs(t0)
            val step1 = if (scheme == "http") {
                Step(
                    id = 1,
                    title = t("未加密（http）"),
                    note = t("局域网可用 · 明文传输"),
                    mark = Mark.WARN,
                )
            } else if (observer.matchedPin) {
                Step(
                    id = 1,
                    title = t("已信任自定义证书"),
                    note = observer.observedLeaf?.let { PinnedTls.shortFingerprint(PinnedTls.sha256Hex(it)) } ?: t("已信任证书"),
                    mark = Mark.OK,
                    code = true,
                )
            } else {
                val expiry = observer.observedLeaf?.notAfter?.let { date ->
                    val cal = Calendar.getInstance().apply { time = date }
                    t("到 %lld 年 %lld 月", cal.get(Calendar.YEAR).toLong(), (cal.get(Calendar.MONTH) + 1).toLong())
                } ?: t("已验证")
                Step(id = 1, title = t("证书有效"), note = expiry, mark = Mark.OK)
            }

            emit(
                state.copy(
                    steps = listOf(
                        state.steps[0].copy(mark = Mark.OK, note = "$reachMs ms"),
                        step1,
                        state.steps[2].copy(mark = Mark.RUNNING),
                        state.steps[3],
                    ),
                ),
            )

            // Step 2: PROPFIND Depth: 0 on base URL (checks credentials AND that URL is a WebDAV endpoint)
            val propBody = """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/></d:prop></d:propfind>"""
                .toRequestBody("application/xml".toMediaType())
            val (propCode, propDetail) = try {
                withContext(Dispatchers.IO) {
                    val r = req(normalizedUrl, "PROPFIND", propBody).newBuilder().header("Depth", "0").build()
                    client.newCall(r).execute().use { resp ->
                        val detail = if (resp.code !in 200..299) {
                            PinnedTls.extractServerDetail(runCatching { resp.body?.string() }.getOrNull(), resp.header("Content-Type"))
                        } else {
                            null
                        }
                        resp.code to detail
                    }
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                return stop(
                    at = 2,
                    title = t("账号验证中断"),
                    note = Sync.message(e),
                    fix = Fix(headline = t("网络连接不稳定，请重试。"), before = ""),
                )
            }

            when (propCode) {
                in 200..299 -> {
                    emit(
                        state.copy(
                            steps = state.steps.mapIndexed { i, s ->
                                when (i) {
                                    2 -> s.copy(mark = Mark.OK, note = account.user.ifEmpty { t("匿名") })
                                    3 -> s.copy(mark = Mark.RUNNING)
                                    else -> s
                                }
                            },
                        ),
                    )
                }
                401, 403 -> {
                    val fix = if (jianguo) {
                        Fix(
                            headline = t("坚果云需要使用应用密码，而非登录密码。"),
                            before = t("在网页版打开 "),
                            path = t("账户信息 › 安全选项 › 第三方应用管理"),
                            after = t("，添加一个应用，把生成的密码粘贴到上面。"),
                            link = t("打开坚果云网页版"),
                            url = "https://www.jianguoyun.com/d/account#safe",
                        )
                    } else {
                        Fix(
                            headline = t("请核对账号、密码及访问权限。"),
                            before = t("开启两步验证的服务（Nextcloud、群晖）需创建"),
                            path = t("应用密码"),
                            after = t("；OpenList / AList 需在后台给该账号勾选「WebDAV 读取」和「WebDAV 管理」。"),
                            serverDetail = propDetail,
                        )
                    }
                    return stop(at = 2, title = t("账号或密码有误"), note = "HTTP $propCode", code = true, fix = fix)
                }
                404, 405 -> {
                    return stop(
                        at = 2,
                        title = t("路径不是有效的 WebDAV 目录"),
                        note = "PROPFIND $propCode",
                        code = true,
                        fix = Fix(
                            headline = t("地址末尾路径可能有误，或服务器拦截了 WebDAV 请求。"),
                            before = t("坚果云填 …/dav/；OpenList / AList 填 "),
                            path = t("…/dav/网盘挂载名/"),
                            after = t("（不能直接填网页首页）；Nextcloud 填 …/remote.php/dav/files/账号/；若有 Nginx/宝塔反向代理，请放行 PROPFIND / MKCOL / PUT。"),
                            serverDetail = propDetail,
                        ),
                    )
                }
                else -> {
                    return stop(
                        at = 2,
                        title = t("服务器返回错误（%lld）", propCode),
                        note = "HTTP $propCode",
                        code = true,
                        fix = Fix(
                            headline = t("服务器返回异常。"),
                            before = t("请稍后重试；若持续出现，请查看服务端日志。"),
                            serverDetail = propDetail,
                        ),
                    )
                }
            }

            // Step 3: Folder creation (MKCOL) + 405 disambiguation + write/delete probe (PUT + DELETE)
            try {
                var sawFinalMkcol405 = false
                var mkcolDetail: String? = null
                if (segments.isNotEmpty()) {
                    var current = baseNoSlash
                    for ((index, seg) in segments.withIndex()) {
                        current = "$current/${enc(seg)}"
                        val isLast = index == segments.lastIndex
                        val (mkCode, detail) = withContext(Dispatchers.IO) {
                            client.newCall(req("$current/", "MKCOL")).execute().use { resp ->
                                val d = if (resp.code !in 200..299) {
                                    PinnedTls.extractServerDetail(runCatching { resp.body?.string() }.getOrNull(), resp.header("Content-Type"))
                                } else {
                                    null
                                }
                                resp.code to d
                            }
                        }
                        when {
                            mkCode in 200..299 -> Unit
                            mkCode == 405 -> {
                                if (isLast) {
                                    sawFinalMkcol405 = true
                                    mkcolDetail = detail
                                }
                            }
                            !isLast && (mkCode == 301 || mkCode == 403) -> Unit
                            mkCode == 507 -> return stop(
                                at = 3,
                                title = t("网盘空间不足"),
                                note = "HTTP 507",
                                code = true,
                                fix = Fix(
                                    headline = t("请清理部分网盘空间后重试。"),
                                    before = t("语阅同步仅需占用少量空间（约数百 KB）。"),
                                ),
                            )
                            mkCode == 409 -> return stop(
                                at = 3,
                                title = t("上级目录不存在"),
                                note = "MKCOL 409",
                                code = true,
                                fix = Fix(
                                    headline = t("无法逐级创建此目录路径。"),
                                    before = t("请先在网盘中创建上级目录，或将「文件夹」改为单层名称（如 yuyue）。"),
                                    serverDetail = detail,
                                ),
                            )
                            mkCode == 401 || mkCode == 403 -> return stop(
                                at = 3,
                                title = t("没有创建目录的权限"),
                                note = "MKCOL $mkCode",
                                code = true,
                                fix = Fix(
                                    headline = t("当前账号没有在此处新建目录的权限。"),
                                    before = t("请在网盘或 OpenList / AList 后台为该账号开启「WebDAV 管理」和创建目录权限，或先手动创建目标目录。"),
                                    serverDetail = detail,
                                ),
                            )
                            else -> return stop(
                                at = 3,
                                title = t("无法创建目录"),
                                note = "MKCOL $mkCode",
                                code = true,
                                fix = Fix(
                                    headline = t("服务器拒绝创建目录（HTTP %lld）。", mkCode),
                                    before = t("请检查地址是否指向可写目录，或查看服务端日志。"),
                                    serverDetail = detail,
                                ),
                            )
                        }
                    }
                }

                // RFC 4918: MKCOL 405 is ambiguous ("already exists" vs "MKCOL not allowed on this path").
                // Confirm the target directory genuinely exists via PROPFIND Depth: 0.
                if (sawFinalMkcol405) {
                    val (dirCode, dirDetail) = withContext(Dispatchers.IO) {
                        val r = req(dirUrl, "PROPFIND", propBody).newBuilder().header("Depth", "0").build()
                        client.newCall(r).execute().use { resp ->
                            val d = if (resp.code !in 200..299) {
                                PinnedTls.extractServerDetail(runCatching { resp.body?.string() }.getOrNull(), resp.header("Content-Type"))
                            } else {
                                null
                            }
                            resp.code to d
                        }
                    }
                    if (dirCode !in 200..299) {
                        return stop(
                            at = 3,
                            title = t("无法创建目录"),
                            note = "MKCOL 405",
                            code = true,
                            fix = Fix(
                                headline = t("服务器拒绝在此路径创建目录（HTTP 405）。"),
                                before = t("若使用 OpenList / AList，不能直接创建在虚拟根目录 /dav/ 下，请将地址填至已挂载的具体网盘目录（如 "),
                                path = t("…/dav/百度网盘/"),
                                after = t("），并在后台给账号开启「WebDAV 管理」和「创建目录」权限。"),
                                serverDetail = mkcolDetail ?: dirDetail,
                            ),
                        )
                    }
                }

                // Write & clean up a tiny probe file
                val probeName = ".yuyue-check-${UUID.randomUUID().toString().take(8)}"
                val probeUrl = dirUrl + enc(probeName)
                val (putCode, putDetail) = withContext(Dispatchers.IO) {
                    val body = "ok".toByteArray().toRequestBody("application/octet-stream".toMediaType())
                    client.newCall(req(probeUrl, "PUT", body)).execute().use { resp ->
                        val d = if (resp.code !in 200..299) {
                            PinnedTls.extractServerDetail(runCatching { resp.body?.string() }.getOrNull(), resp.header("Content-Type"))
                        } else {
                            null
                        }
                        resp.code to d
                    }
                }
                if (putCode !in 200..299) {
                    return when (putCode) {
                        507 -> stop(
                            at = 3,
                            title = t("网盘空间不足"),
                            note = "HTTP 507",
                            code = true,
                            fix = Fix(
                                headline = t("请清理部分网盘空间后重试。"),
                                before = t("语阅同步仅需占用少量空间（约数百 KB）。"),
                            ),
                        )
                        405 -> stop(
                            at = 3,
                            title = t("无法写入文件"),
                            note = "PUT 405",
                            code = true,
                            fix = Fix(
                                headline = t("服务器拒绝向此目录写入文件（HTTP 405）。"),
                                before = t("若用 OpenList / AList：① 地址需指向具体挂载的网盘子目录（不能直接写进 "),
                                path = "/dav/",
                                after = t(" 虚拟根目录）；② 后台账号需开启「WebDAV 管理」和上传权限；③ 若后端为百度网盘等网盘，查看 OpenList 日志确认是否底层写入失败；④ 若有反向代理，请放行 PUT。"),
                                serverDetail = putDetail,
                            ),
                        )
                        401, 403 -> stop(
                            at = 3,
                            title = t("目录没有写入权限"),
                            note = "PUT $putCode",
                            code = true,
                            fix = Fix(
                                headline = t("当前账号没有此目录的写入权限。"),
                                before = t("请更换可写目录，或在网盘 / OpenList 后台为该账号开启写入与「WebDAV 管理」权限。"),
                                serverDetail = putDetail,
                            ),
                        )
                        else -> stop(
                            at = 3,
                            title = t("无法写入该目录"),
                            note = "PUT $putCode",
                            code = true,
                            fix = Fix(
                                headline = t("写入测试文件失败（HTTP %lld）。", putCode),
                                before = t("请检查目标目录是否可写，或查看服务端日志排查原因。"),
                                serverDetail = putDetail,
                            ),
                        )
                    }
                }

                // Best-effort cleanup of probe file
                withContext(Dispatchers.IO) {
                    runCatching { client.newCall(req(probeUrl, "DELETE")).execute().close() }
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                return stop(
                    at = 3,
                    title = t("无法写入该目录"),
                    note = Sync.message(e),
                    fix = Fix(headline = t("网络连接不稳定，请重试。"), before = ""),
                )
            }

            val folderNote = "/" + segments.joinToString("/")
            return done(
                state.copy(
                    steps = state.steps.mapIndexed { i, s ->
                        if (i == 3) s.copy(mark = Mark.OK, note = folderNote) else s
                    },
                ),
            )
        }
    }
}
