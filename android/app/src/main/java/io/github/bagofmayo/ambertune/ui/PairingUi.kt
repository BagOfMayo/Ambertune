package io.github.bagofmayo.ambertune.ui

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.pairing.PairState
import io.github.bagofmayo.ambertune.pairing.PairedPc
import io.github.bagofmayo.ambertune.pairing.PairingProtocol
import io.github.bagofmayo.ambertune.pairing.PcResult
import io.github.bagofmayo.ambertune.pairing.PcStatus
import java.text.DateFormat
import java.util.Date
import java.util.concurrent.Executors

/** Settings › Your PC: what Settings needs from pairing. */
interface PairingActions {
    fun pairWith()

    fun check(pc: PairedPc)

    fun forget(pc: PairedPc)

    /** Send to the PC ([toPc]) or get from it. */
    fun transfer(pc: PairedPc, toPc: Boolean)
}

/** Settings › Your PC: the paired PCs, how each is doing, and Pair with a PC. */
@Composable
fun ColumnScope.YourPcOptions(pcs: List<PairedPc>, status: Map<String, PcStatus>, actions: PairingActions) {
    val colors = MaterialTheme.colorScheme
    Text(stringResource(R.string.your_pc_text), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
    if (pcs.isEmpty()) {
        Text(stringResource(R.string.no_pcs), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 12.dp))
    }
    for (pc in pcs) {
        Column(Modifier.fillMaxWidth().padding(top = 12.dp).testTag("pc ${pc.name}")) {
            Text(pc.name, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, color = colors.onSurface)
            Text(statusText(pc, status[pc.id] ?: PcStatus.Unknown), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
            FlowRow(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { actions.transfer(pc, toPc = true) }, modifier = Modifier.testTag("send to ${pc.name}")) { Text(stringResource(R.string.send_to_pc)) }
                Button(onClick = { actions.transfer(pc, toPc = false) }, modifier = Modifier.testTag("get from ${pc.name}")) { Text(stringResource(R.string.get_from_pc)) }
            }
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { actions.check(pc) }, enabled = status[pc.id] != PcStatus.Checking) { Text(stringResource(R.string.check_connection)) }
                TextButton(onClick = { actions.forget(pc) }) { Text(stringResource(R.string.forget_pc)) }
            }
        }
    }
    Button(onClick = actions::pairWith, modifier = Modifier.padding(top = 12.dp, bottom = 8.dp).testTag("pair with a pc")) { Text(stringResource(R.string.pair_with_pc)) }
}

@Composable
private fun statusText(pc: PairedPc, status: PcStatus): String {
    val paired = stringResource(R.string.paired_on, DateFormat.getDateInstance(DateFormat.MEDIUM).format(Date(pc.paired)))
    return when (status) {
        PcStatus.Checking -> stringResource(R.string.pc_checking)
        PcStatus.Connected -> stringResource(R.string.pc_connected)
        PcStatus.Unreachable -> stringResource(R.string.pc_unreachable)
        PcStatus.Forgotten -> stringResource(R.string.pc_forgotten)
        PcStatus.NotThatPc -> stringResource(R.string.pc_not_that_pc)
        PcStatus.Unknown -> pc.lastSeen?.let { stringResource(R.string.pc_last_connected, DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT).format(Date(it))) } ?: paired
    }
}

/** Pairing with a PC: scan its QR code, or type its address and code. */
@Composable
fun PairDialog(state: PairState, onPair: (PairingProtocol.Target) -> Unit, onDismiss: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val context = LocalContext.current
    val hasCamera = remember { context.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY) }
    var typing by rememberSaveable { mutableStateOf(!hasCamera) }
    var permission by remember { mutableStateOf(ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) }
    var denied by rememberSaveable { mutableStateOf(false) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        permission = granted
        denied = !granted
        if (!granted) typing = true
    }
    var notOurs by remember { mutableStateOf(false) }
    var cameraFailed by rememberSaveable { mutableStateOf(false) }
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(color = colors.background, modifier = Modifier.fillMaxSize().testTag("pair dialog")) {
            Column(Modifier.safeDrawingPadding().imePadding().verticalScroll(rememberScrollState()).padding(20.dp)) {
                Text(stringResource(R.string.pair_with_pc), style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.SemiBold, color = colors.onSurface)
                Text(stringResource(R.string.pair_steps), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))

                when (state) {
                    is PairState.Done -> {
                        Result(stringResource(R.string.paired_with, state.pcName), good = true)
                        Button(onClick = onDismiss, modifier = Modifier.padding(top = 16.dp).testTag("pair done")) { Text(stringResource(R.string.tour_done)) }
                        return@Column
                    }
                    PairState.Working -> Row(Modifier.padding(top = 20.dp), verticalAlignment = Alignment.CenterVertically) {
                        CircularProgressIndicator(Modifier.padding(end = 12.dp))
                        Text(stringResource(R.string.pairing_now), color = colors.onSurface)
                    }
                    is PairState.Failed -> Result(failedText(state.why), good = false)
                    PairState.Idle -> Unit
                }

                if (!typing) {
                    LaunchedEffect(Unit) { if (!permission) ask.launch(Manifest.permission.CAMERA) }
                    if (permission && state != PairState.Working) {
                        Box(
                            Modifier.fillMaxWidth().padding(top = 16.dp).aspectRatio(1f)
                                .background(colors.surfaceContainer, RoundedCornerShape(16.dp))
                                .border(2.dp, colors.primary, RoundedCornerShape(16.dp)),
                        ) {
                            QrScanner(Modifier.fillMaxSize().padding(2.dp), onFailed = {
                                cameraFailed = true
                                typing = true
                            }) { text ->
                                val target = PairingProtocol.parseQr(text)
                                if (target == null) notOurs = true else onPair(target)
                            }
                        }
                        Text(
                            stringResource(if (notOurs) R.string.scan_not_ours else R.string.scan_hint),
                            style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp),
                        )
                    }
                    TextButton(onClick = { typing = true }, modifier = Modifier.padding(top = 8.dp).testTag("type the code")) { Text(stringResource(R.string.type_code_instead)) }
                } else {
                    TypedCode(enabled = state != PairState.Working, onPair = onPair)
                    if (cameraFailed) Text(stringResource(R.string.camera_failed), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
                    if (denied) Text(stringResource(R.string.camera_denied), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
                    if (hasCamera && !cameraFailed) TextButton(onClick = { typing = false }, modifier = Modifier.padding(top = 8.dp)) { Text(stringResource(R.string.scan_instead)) }
                }
                TextButton(onClick = onDismiss, modifier = Modifier.padding(top = 4.dp)) { Text(stringResource(R.string.cancel)) }
            }
        }
    }
}

@Composable
private fun TypedCode(enabled: Boolean, onPair: (PairingProtocol.Target) -> Unit) {
    var address by rememberSaveable { mutableStateOf("") }
    var code by rememberSaveable { mutableStateOf("") }
    val target = PairingProtocol.typed(address, code)
    Text(stringResource(R.string.type_code_text), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(top = 16.dp))
    OutlinedTextField(
        value = address, onValueChange = { address = it.take(60) }, singleLine = true, enabled = enabled,
        label = { Text(stringResource(R.string.pc_address)) }, placeholder = { Text("192.168.1.20") },
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Next),
        modifier = Modifier.fillMaxWidth().padding(top = 8.dp).testTag("pc address"),
    )
    OutlinedTextField(
        value = code, onValueChange = { code = it.take(24) }, singleLine = true, enabled = enabled,
        label = { Text(stringResource(R.string.pairing_code)) }, placeholder = { Text("ABCD-EFGH-JKLM-NPQR") },
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Characters, keyboardType = KeyboardType.Ascii, imeAction = ImeAction.Done),
        modifier = Modifier.fillMaxWidth().padding(top = 8.dp).testTag("pairing code"),
    )
    Button(onClick = { target?.let(onPair) }, enabled = enabled && target != null, modifier = Modifier.padding(top = 12.dp).testTag("pair")) {
        Text(stringResource(R.string.pair))
    }
}

@Composable
private fun Result(text: String, good: Boolean) {
    val colors = MaterialTheme.colorScheme
    Surface(
        color = if (good) colors.primaryContainer else colors.errorContainer,
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier.fillMaxWidth().padding(top = 16.dp),
    ) {
        Text(text, color = if (good) colors.onPrimaryContainer else colors.onErrorContainer, modifier = Modifier.padding(14.dp).testTag("pair result"))
    }
}

@Composable
private fun failedText(why: PcResult): String = stringResource(
    when (why) {
        PcResult.Unreachable -> R.string.pair_unreachable
        PcResult.NotThatPc -> R.string.pair_not_that_pc
        is PcResult.Refused -> when (why.reason) {
            "code" -> R.string.pair_wrong_code
            "expired" -> R.string.pair_expired
            "not-pairing" -> R.string.pair_not_pairing
            else -> R.string.pair_failed
        }
        else -> R.string.pair_failed
    },
)

/** The camera, reading QR codes (ZXing, on the phone: nothing leaves it). [onFound] gets each new code's text. */
@Composable
private fun QrScanner(modifier: Modifier, onFailed: () -> Unit, onFound: (String) -> Unit) {
    val context = LocalContext.current
    val lifecycle = LocalLifecycleOwner.current
    val executor = remember { Executors.newSingleThreadExecutor() }
    val reader = remember { QRCodeReader() }
    var last by remember { mutableStateOf("") }
    val preview = remember { PreviewView(context).apply { scaleType = PreviewView.ScaleType.FILL_CENTER } }
    DisposableEffect(lifecycle) {
        val future = ProcessCameraProvider.getInstance(context)
        future.addListener({
            val provider = future.get()
            val shown = Preview.Builder().build().also { it.surfaceProvider = preview.surfaceProvider }
            val analysis = ImageAnalysis.Builder().setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST).build()
            analysis.setAnalyzer(executor) { image ->
                runCatching {
                    val plane = image.planes[0]
                    val bytes = ByteArray(plane.buffer.remaining()).also { plane.buffer.get(it) }
                    val source = PlanarYUVLuminanceSource(bytes, plane.rowStride, image.height, 0, 0, image.width, image.height, false)
                    val hints = mapOf(DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE), DecodeHintType.TRY_HARDER to true)
                    reader.decode(BinaryBitmap(HybridBinarizer(source)), hints).text
                }.getOrNull()?.let { text ->
                    reader.reset()
                    if (text != last) {
                        last = text
                        ContextCompat.getMainExecutor(context).execute { onFound(text) }
                    }
                }
                image.close()
            }
            runCatching {
                provider.unbindAll()
                provider.bindToLifecycle(lifecycle, CameraSelector.DEFAULT_BACK_CAMERA, shown, analysis)
            }.onFailure {
                io.github.bagofmayo.ambertune.AppLog.warn("The camera couldn't start", it)
                onFailed()
            }
        }, ContextCompat.getMainExecutor(context))
        onDispose {
            runCatching { future.get().unbindAll() }
            executor.shutdown()
        }
    }
    AndroidView({ preview }, modifier)
}
