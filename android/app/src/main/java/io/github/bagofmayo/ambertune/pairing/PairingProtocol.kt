package io.github.bagofmayo.ambertune.pairing

import android.net.Uri
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * How Ambertune on the phone and on the PC pair and recognise each other, over the home Wi-Fi only (the same as the
 * PC's Ambertune.Core.Pairing.PairingProtocol; PairingTest checks it against the PC's own results).
 *
 * The PC shows a QR code with its addresses, port, a one-time code and its certificate's fingerprint; the phone
 * connects with TLS and checks the certificate. Typed by hand there's no fingerprint, so both sides prove they know the
 * code for the certificate the phone saw ([phoneProof], [pcProof]). Pairing gives the phone a secret token; later the
 * phone checks the PC's certificate and shows its token ("hello").
 */
object PairingProtocol {
    const val VERSION = 1
    const val DEFAULT_PORT = 47321
    const val DISCOVERY_PORT = 47322
    const val CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
    const val CODE_LENGTH = 16

    /** What a QR code (or what was typed) says: where the PC is, the code, and its certificate if known. */
    data class Target(val addresses: List<String>, val port: Int, val code: String, val fingerprint: String?, val pcName: String?)

    /** A code as typed: capitals, without spaces or dashes. */
    fun normalizeCode(typed: String): String = typed.uppercase().filter { it in 'A'..'Z' || it in '0'..'9' }

    /** Whether a typed code has the right letters and length. */
    fun isCode(typed: String) = normalizeCode(typed).let { c -> c.length == CODE_LENGTH && c.all { it in CODE_ALPHABET } }

    fun phoneProof(code: String, fingerprint: String, phoneId: String) = hmac(code, "ambertune-pair-v1|phone|$fingerprint|$phoneId")

    fun pcProof(code: String, fingerprint: String, phoneId: String, token: String) = hmac(code, "ambertune-pair-v1|pc|$fingerprint|$phoneId|$token")

    fun tokenHash(token: String) = base64Url(MessageDigest.getInstance("SHA-256").digest(token.toByteArray()))

    /** A certificate's fingerprint: SHA-256 of its DER bytes, base64url. */
    fun fingerprint(der: ByteArray) = base64Url(MessageDigest.getInstance("SHA-256").digest(der))

    /** Two proofs, compared in constant time. */
    fun same(a: String, b: String) = MessageDigest.isEqual(a.toByteArray(), b.toByteArray())

    /** A new id for this phone. */
    fun newId(): String = java.util.UUID.randomUUID().toString()

    /** The QR code's text, or null when it isn't Ambertune's. */
    fun parseQr(text: String): Target? {
        if (!text.startsWith("ambertune:pair?")) return null
        val query = Uri.parse("ambertune://pair?" + text.substringAfter('?'))
        if (query.getQueryParameter("v")?.toIntOrNull() != VERSION) return null
        val addresses = query.getQueryParameter("a")?.split(',')?.map { it.trim() }?.filter { it.isNotEmpty() }.orEmpty()
        val port = query.getQueryParameter("p")?.toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
        val code = query.getQueryParameter("c")?.let(::normalizeCode)?.takeIf(::isCode) ?: return null
        val fingerprint = query.getQueryParameter("f")?.takeIf { it.isNotEmpty() } ?: return null
        if (addresses.isEmpty()) return null
        return Target(addresses, port, code, fingerprint, query.getQueryParameter("n"))
    }

    /** What was typed: "192.168.1.20" or "192.168.1.20:47400", and the code. Null: something's not right. */
    fun typed(address: String, code: String): Target? {
        val a = address.trim()
        if (a.isEmpty() || !isCode(code)) return null
        val host = a.substringBeforeLast(':').takeIf { ':' in a } ?: a
        val port = if (':' in a) a.substringAfterLast(':').toIntOrNull()?.takeIf { it in 1..65535 } ?: return null else DEFAULT_PORT
        if (host.isEmpty() || host.any { it.isWhitespace() }) return null
        return Target(listOf(host), port, normalizeCode(code), null, null)
    }

    internal fun base64Url(bytes: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)

    internal fun randomBytes(n: Int) = ByteArray(n).also { SecureRandom().nextBytes(it) }

    private fun hmac(code: String, message: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(normalizeCode(code).toByteArray(), "HmacSHA256"))
        return base64Url(mac.doFinal(message.toByteArray()))
    }
}
