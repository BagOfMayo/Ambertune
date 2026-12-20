package io.github.bagofmayo.ambertune.pairing

import org.json.JSONObject
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.security.SecureRandom
import java.security.cert.X509Certificate
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

/** What pairing or connecting came to. */
sealed interface PcResult {
    data class Paired(val pc: PairedPc) : PcResult

    data class Connected(val pc: PairedPc) : PcResult

    /** The PC couldn't be reached at any address (not on, not on this Wi-Fi, or Windows blocks it). */
    data object Unreachable : PcResult

    /** The code was wrong, ran out, or the PC isn't showing one. */
    data class Refused(val reason: String) : PcResult

    /** The PC answered with another certificate than the one paired with (or couldn't prove it knows the code). */
    data object NotThatPc : PcResult

    /** The PC doesn't know this phone any more (it was removed there). */
    data object Forgotten : PcResult
}

/**
 * Talks to Ambertune on a PC (blocking: call it off the main thread). One TLS connection per message; the PC's
 * certificate is checked against the fingerprint from the QR code or from pairing, never against Android's list of
 * certificate authorities (the PC's certificate is its own).
 */
class PcClient(
    private val phoneId: String,
    private val phoneName: String,
    private val clock: () -> Long = System::currentTimeMillis,
    private val connectTimeoutMs: Int = 3000,
) {
    /** Pairs with the PC [target] points at. */
    fun pair(target: PairingProtocol.Target): PcResult {
        for (address in target.addresses) {
            val connection = open(address, target.port) ?: continue
            connection.use { c ->
                if (target.fingerprint != null && c.fingerprint != target.fingerprint) return PcResult.NotThatPc
                val proof = PairingProtocol.phoneProof(target.code, c.fingerprint, phoneId)
                val answer = c.ask(
                    JSONObject().put("type", "pair").put("version", PairingProtocol.VERSION).put("phoneId", phoneId)
                        .put("phoneName", phoneName).put("proof", proof),
                ) ?: return PcResult.Unreachable
                return when (answer.optString("type")) {
                    "paired" -> {
                        val token = answer.optString("token")
                        // The PC proves it knows the code too: someone in between with another certificate can't.
                        if (token.isEmpty() || !PairingProtocol.same(answer.optString("proof"), PairingProtocol.pcProof(target.code, c.fingerprint, phoneId, token))) {
                            PcResult.NotThatPc
                        } else {
                            PcResult.Paired(
                                PairedPc(
                                    answer.getString("pcId"), answer.optString("pcName").ifEmpty { target.pcName ?: "PC" },
                                    (listOf(address) + target.addresses).distinct(), target.port, c.fingerprint, token, clock(), clock(),
                                ),
                            )
                        }
                    }
                    "error" -> PcResult.Refused(answer.optString("reason"))
                    else -> PcResult.Refused("bad-answer")
                }
            }
        }
        return PcResult.Unreachable
    }

    /** Connects to a paired PC: its last addresses, else wherever it answers on the Wi-Fi. */
    fun hello(pc: PairedPc): PcResult {
        val tried = HashSet<String>()
        for (address in pc.addresses) {
            tried += address
            helloAt(pc, address, pc.port)?.let { return it }
        }
        val found = find(pc.id) ?: return PcResult.Unreachable
        if (found.first in tried && found.second == pc.port) return PcResult.Unreachable
        return helloAt(pc, found.first, found.second) ?: PcResult.Unreachable
    }

    /** Tells the PC to forget this phone (best effort: it's forgotten here either way). */
    fun forget(pc: PairedPc): Boolean {
        for (address in pc.addresses) {
            val c = open(address, pc.port) ?: continue
            c.use {
                if (it.fingerprint != pc.fingerprint) return false
                return it.ask(JSONObject().put("type", "forget").put("phoneId", phoneId).put("token", pc.token))?.optString("type") == "forgotten"
            }
        }
        return false
    }

    private fun helloAt(pc: PairedPc, address: String, port: Int): PcResult? {
        val c = open(address, port) ?: return null
        c.use {
            if (it.fingerprint != pc.fingerprint) return PcResult.NotThatPc
            val answer = it.ask(JSONObject().put("type", "hello").put("version", PairingProtocol.VERSION).put("phoneId", phoneId).put("token", pc.token)) ?: return null
            return when {
                answer.optString("type") == "welcome" -> PcResult.Connected(
                    pc.copy(
                        name = answer.optString("pcName").ifEmpty { pc.name },
                        addresses = (listOf(address) + pc.addresses).distinct().take(6),
                        port = port,
                        lastSeen = clock(),
                    ),
                )
                answer.optString("reason") == "unknown" -> PcResult.Forgotten
                else -> PcResult.Refused(answer.optString("reason"))
            }
        }
    }

    /** Asks the Wi-Fi where the PC with [pcId] is: its address and port, or null when nothing answers. */
    fun find(pcId: String, waitMs: Int = 1500): Pair<String, Int>? = runCatching {
        DatagramSocket().use { socket ->
            socket.broadcast = true
            socket.soTimeout = waitMs
            val ask = "AMBERTUNE-FIND 1 $pcId".toByteArray()
            socket.send(DatagramPacket(ask, ask.size, InetAddress.getByName("255.255.255.255"), PairingProtocol.DISCOVERY_PORT))
            val buffer = ByteArray(200)
            val deadline = clock() + waitMs
            while (clock() < deadline) {
                val packet = DatagramPacket(buffer, buffer.size)
                try {
                    socket.receive(packet)
                } catch (_: SocketTimeoutException) {
                    return@use null
                }
                val parts = String(packet.data, 0, packet.length).split(' ')
                if (parts.size == 4 && parts[0] == "AMBERTUNE-HERE" && parts[1] == "1" && parts[2] == pcId) {
                    val port = parts[3].toIntOrNull() ?: continue
                    return@use packet.address.hostAddress!! to port
                }
            }
            null
        }
    }.getOrNull()

    /**
     * A connection to a paired PC for a send: its last addresses, else wherever it answers on the Wi-Fi. Null: not
     * reachable; [NotThatPc] when it answered with another certificate.
     */
    internal fun connect(pc: PairedPc): Result<Connection?> {
        val tried = HashSet<String>()
        fun at(address: String, port: Int): Connection? = open(address, port)?.also {
            if (it.fingerprint != pc.fingerprint) {
                it.close()
                throw NotThatPc()
            }
        }
        return runCatching {
            for (address in pc.addresses) {
                tried += address
                at(address, pc.port)?.let { return@runCatching it }
            }
            val found = find(pc.id) ?: return@runCatching null
            if (found.first in tried && found.second == pc.port) null else at(found.first, found.second)
        }
    }

    internal class NotThatPc : Exception()

    internal val id get() = phoneId

    internal class Connection(val socket: SSLSocket, val fingerprint: String) : AutoCloseable {
        fun ask(message: JSONObject): JSONObject? = try {
            socket.outputStream.write((message.toString() + "\n").toByteArray())
            socket.outputStream.flush()
            val bytes = java.io.ByteArrayOutputStream()
            val input = socket.inputStream
            while (bytes.size() < 16 * 1024) {
                val b = input.read()
                if (b < 0 || b == '\n'.code) break
                bytes.write(b)
            }
            JSONObject(bytes.toString(Charsets.UTF_8.name()))
        } catch (_: Exception) {
            null
        }

        override fun close() = runCatching { socket.close() }.let { }
    }

    /** A TLS connection, with the PC's certificate's fingerprint (checked by the caller), or null: no answer. */
    private fun open(address: String, port: Int): Connection? {
        var seen: X509Certificate? = null
        // Takes whatever certificate the PC shows and keeps it: it's checked against the fingerprint right after.
        val keep = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw java.security.cert.CertificateException()

            override fun checkServerTrusted(chain: Array<out X509Certificate>, authType: String?) {
                seen = chain.firstOrNull() ?: throw java.security.cert.CertificateException("No certificate")
            }

            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        return try {
            val context = SSLContext.getInstance("TLS").apply { init(null, arrayOf(keep), SecureRandom()) }
            val plain = Socket()
            plain.connect(InetSocketAddress(address, port), connectTimeoutMs)
            plain.soTimeout = 15_000
            val tls = context.socketFactory.createSocket(plain, address, port, true) as SSLSocket
            tls.startHandshake()
            val certificate = seen ?: run {
                tls.close()
                return null
            }
            Connection(tls, PairingProtocol.fingerprint(certificate.encoded))
        } catch (e: IOException) {
            android.util.Log.i("Ambertune", "No connection to $address:$port: $e")
            null
        } catch (_: IllegalArgumentException) {
            null
        }
    }
}
