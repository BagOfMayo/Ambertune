package io.github.bagofmayo.ambertune

import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureScreenRoboImage
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.RGBLuminanceSource
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import com.google.zxing.qrcode.QRCodeWriter
import io.github.bagofmayo.ambertune.pairing.PairState
import io.github.bagofmayo.ambertune.pairing.PairedPc
import io.github.bagofmayo.ambertune.pairing.PairedPcs
import io.github.bagofmayo.ambertune.pairing.PairingProtocol
import io.github.bagofmayo.ambertune.pairing.PcResult
import io.github.bagofmayo.ambertune.pairing.PcStatus
import io.github.bagofmayo.ambertune.playback.PlaybackPrefs
import io.github.bagofmayo.ambertune.library.TransferEnd
import io.github.bagofmayo.ambertune.library.TransferState
import io.github.bagofmayo.ambertune.pairing.TransferOptions
import io.github.bagofmayo.ambertune.pairing.TransferOutcome
import io.github.bagofmayo.ambertune.pairing.TransferProgress
import io.github.bagofmayo.ambertune.ui.PairDialog
import io.github.bagofmayo.ambertune.ui.TransferDialog
import io.github.bagofmayo.ambertune.ui.PairingActions
import io.github.bagofmayo.ambertune.ui.PhoneVolumeNow
import io.github.bagofmayo.ambertune.ui.SettingsScreen
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import org.json.JSONArray
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File
import java.nio.file.Files

/** Pairing with the PC, the same as the PC's code (tools/desktop-reference wrote pairing.json). */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class PairingTest {
    @get:Rule
    val compose = createComposeRule()

    private val cases = JSONArray(javaClass.getResource("/desktop-reference/pairing.json")!!.readText())

    @Test
    fun proofsAreThePcs() {
        for (i in 0 until cases.length()) {
            val c = cases.getJSONObject(i)
            val code = c.getString("code")
            assertEquals(c.getString("phoneProof"), PairingProtocol.phoneProof(code, c.getString("fingerprint"), c.getString("phoneId")))
            assertEquals(c.getString("phoneProof"), PairingProtocol.phoneProof(c.getString("typed"), c.getString("fingerprint"), c.getString("phoneId")))
            assertEquals(c.getString("pcProof"), PairingProtocol.pcProof(code, c.getString("fingerprint"), c.getString("phoneId"), c.getString("token")))
            assertEquals(c.getString("tokenHash"), PairingProtocol.tokenHash(c.getString("token")))
            val target = PairingProtocol.parseQr(c.getString("qr"))!!
            assertEquals(listOf("192.168.1.20", "10.0.0.5"), target.addresses)
            assertEquals(47321, target.port)
            assertEquals(code, target.code)
            assertEquals(c.getString("fingerprint"), target.fingerprint)
            assertEquals("Living room PC", target.pcName)
        }
    }

    @Test
    fun qrCodesAndTypedCodes() {
        // A QR code drawn and read back, as the camera would.
        val text = cases.getJSONObject(0).getString("qr")
        val matrix = QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 300, 300)
        val pixels = IntArray(300 * 300) { i -> if (matrix[i % 300, i / 300]) 0xFF000000.toInt() else -1 }
        val read = QRCodeReader().decode(BinaryBitmap(HybridBinarizer(RGBLuminanceSource(300, 300, pixels)))).text
        assertNotNull(PairingProtocol.parseQr(read))

        assertNull(PairingProtocol.parseQr("https://example.com"))
        assertNull(PairingProtocol.parseQr("ambertune:pair?v=2&a=1.2.3.4&p=1&c=ABCDEFGHJKLMNPQR&f=x"))
        assertNull(PairingProtocol.parseQr("ambertune:pair?v=1&a=1.2.3.4&p=1&c=SHORT&f=x"))

        val typed = PairingProtocol.typed(" 192.168.1.20 ", "abcd-efgh-jklm-npqr")!!
        assertEquals(listOf("192.168.1.20"), typed.addresses)
        assertEquals(PairingProtocol.DEFAULT_PORT, typed.port)
        assertEquals("ABCDEFGHJKLMNPQR", typed.code)
        assertNull(typed.fingerprint) // typed: the proofs check the PC instead
        assertEquals(47400, PairingProtocol.typed("192.168.1.20:47400", "ABCDEFGHJKLMNPQR")!!.port)
        assertNull(PairingProtocol.typed("192.168.1.20", "ABCD-EFGH")) // too short
        assertNull(PairingProtocol.typed("192.168.1.20", "ABCD-EFGH-JKLM-NPQ1")) // 1 isn't one of the code's letters
        assertNull(PairingProtocol.typed("", "ABCDEFGHJKLMNPQR"))
        assertNull(PairingProtocol.typed("1.2.3.4:99999", "ABCDEFGHJKLMNPQR"))
    }

    @Test
    fun pairedPcsAreKept() {
        val folder = Files.createTempDirectory("pairing").toFile()
        try {
            val store = PairedPcs(File(folder, "pairing"))
            val id = store.phoneId
            assertEquals(id, PairedPcs(File(folder, "pairing")).phoneId) // made once
            val pc = PairedPc("pc-1", "Living room PC", listOf("192.168.1.20"), 47321, "fp", "token", 1000)
            store.save(pc)
            store.save(pc.copy(lastSeen = 2000, addresses = listOf("192.168.1.30", "192.168.1.20")))
            val again = PairedPcs(File(folder, "pairing")).all().single()
            assertEquals(2000L, again.lastSeen)
            assertEquals(listOf("192.168.1.30", "192.168.1.20"), again.addresses)
            store.remove("pc-1")
            assertTrue(store.all().isEmpty())
        } finally {
            folder.deleteRecursively()
        }
    }

    @Test
    fun yourPcInSettings() {
        val pcs = listOf(
            PairedPc("pc-1", "Living room PC", listOf("192.168.1.20"), 47321, "fp", "t", 1_765_000_000_000),
            PairedPc("pc-2", "Laptop", listOf("192.168.1.31"), 47321, "fp2", "t", 1_765_000_000_000),
        )
        var pairs = 0
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SettingsScreen(
                    allOpen = true, prefs = PlaybackPrefs(), volume = PhoneVolumeNow(), onChange = {}, onPreview = {}, onBack = {},
                    pairing = object : PairingActions {
                        override fun pairWith() {
                            pairs++
                        }
                        override fun check(pc: PairedPc) {}
                        override fun forget(pc: PairedPc) {}
                        override fun transfer(pc: PairedPc, toPc: Boolean) {}
                    },
                    pcs = pcs,
                    pcStatus = mapOf("pc-1" to PcStatus.Connected, "pc-2" to PcStatus.Unreachable),
                )
            }
        }
        compose.onNodeWithTag("pc Laptop").performScrollTo()
        captureScreenRoboImage("$SHOTS/your-pc-dark.png")
        compose.onNodeWithTag("pair with a pc").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(1, pairs) }
    }

    @Test
    fun typingTheCode() {
        var asked: PairingProtocol.Target? = null
        compose.setContent {
            AmbertuneTheme(darkTheme = false) {
                PairDialog(PairState.Failed(PcResult.Refused("code")), onPair = { asked = it }, onDismiss = {})
            }
        }
        // No camera here (Robolectric): it starts with typing.
        compose.onNodeWithTag("pair").assertIsNotEnabled()
        compose.onNodeWithTag("pc address").performTextInput("192.168.1.20")
        compose.onNodeWithTag("pairing code").performTextInput("abcd-efgh-jklm-npqr")
        compose.onNodeWithTag("pair").assertIsEnabled()
        captureScreenRoboImage("$SHOTS/pair-typing-light.png")
        compose.onNodeWithTag("pair").performClick()
        compose.runOnIdle { assertEquals("ABCDEFGHJKLMNPQR", asked!!.code) }
    }

    @Test
    fun sendingToThePc() {
        var started: TransferOptions? = null
        var state by androidx.compose.runtime.mutableStateOf<TransferState?>(null)
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                TransferDialog("Living room PC", toPc = true, initial = TransferOptions(plays = false), state = state,
                    onStart = { started = it }, onStop = {}, onClose = {})
            }
        }
        captureScreenRoboImage("$SHOTS/send-to-pc-dark.png")
        compose.onNodeWithTag("start transfer").performClick()
        compose.runOnIdle { assertEquals(TransferOptions(plays = false), started) }

        state = TransferState("Living room PC", toPc = true, TransferProgress.Moving(52_000_000, 210_000_000, 40, 9, "Paper Planets.mp3"))
        compose.onNodeWithTag("transfer status").assertExists()
        captureScreenRoboImage("$SHOTS/send-to-pc-going-dark.png")

        state = state!!.copy(progress = null, end = TransferEnd.Done(40, 2, 15, 0, 120, 0, keptBefore = false))
        compose.onNodeWithTag("transfer result").assertExists()
        state = state!!.copy(end = TransferEnd.Stopped(TransferOutcome.Lost))
        compose.onNodeWithTag("close transfer").assertExists()
    }
}
