package io.github.bagofmayo.ambertune.pairing

import android.app.Application
import android.os.Build
import android.provider.Settings
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import io.github.bagofmayo.ambertune.AppLog
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/** How a paired PC is doing. */
enum class PcStatus { Unknown, Checking, Connected, Unreachable, Forgotten, NotThatPc }

/** Pairing: being done, done, or what went wrong. */
sealed interface PairState {
    data object Idle : PairState

    data object Working : PairState

    data class Done(val pcName: String) : PairState

    data class Failed(val why: PcResult) : PairState
}

/** The PCs this phone is paired with, pairing a new one, and checking that they can be reached. */
class PairingViewModel(application: Application) : AndroidViewModel(application) {
    private val store = PairedPcs(File(application.filesDir, "pairing"))
    /** Talks to the paired PCs (sends use it too). */
    val client by lazy { PcClient(store.phoneId, phoneName(application)) }

    private val _pcs = MutableStateFlow(store.all())
    val pcs: StateFlow<List<PairedPc>> = _pcs.asStateFlow()

    private val _status = MutableStateFlow<Map<String, PcStatus>>(emptyMap())
    val status: StateFlow<Map<String, PcStatus>> = _status.asStateFlow()

    private val _pairing = MutableStateFlow<PairState>(PairState.Idle)
    val pairing: StateFlow<PairState> = _pairing.asStateFlow()

    fun pair(target: PairingProtocol.Target) {
        if (_pairing.value == PairState.Working) return
        _pairing.value = PairState.Working
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) { client.pair(target) }
            if (result is PcResult.Paired) {
                withContext(Dispatchers.IO) { store.save(result.pc) }
                _pcs.value = store.all()
                _status.update { it + (result.pc.id to PcStatus.Connected) }
                AppLog.info("Paired with a PC")
                _pairing.value = PairState.Done(result.pc.name)
            } else {
                AppLog.warn("Pairing with a PC failed: $result")
                _pairing.value = PairState.Failed(result)
            }
        }
    }

    fun resetPairing() {
        if (_pairing.value != PairState.Working) _pairing.value = PairState.Idle
    }

    /** Connects to each paired PC once (Settings › Your PC shows how they're doing). */
    fun checkAll() = _pcs.value.forEach(::check)

    fun check(pc: PairedPc) {
        if (_status.value[pc.id] == PcStatus.Checking) return
        _status.update { it + (pc.id to PcStatus.Checking) }
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) { client.hello(pc) }
            val status = when (result) {
                is PcResult.Connected -> {
                    withContext(Dispatchers.IO) { store.save(result.pc) } // its address may have changed
                    _pcs.value = store.all()
                    PcStatus.Connected
                }
                PcResult.Forgotten -> PcStatus.Forgotten
                PcResult.NotThatPc -> PcStatus.NotThatPc
                else -> PcStatus.Unreachable
            }
            _status.update { it + (pc.id to status) }
        }
    }

    /** Unpairs: the PC is told when it can be reached; it's forgotten here either way. */
    fun forget(pc: PairedPc) {
        viewModelScope.launch {
            withContext(Dispatchers.IO) {
                runCatching { client.forget(pc) }
                store.remove(pc.id)
            }
            _pcs.value = store.all()
            _status.update { it - pc.id }
        }
    }

    companion object {
        /** The phone's name as its owner set it (Settings › About phone), else its model. */
        fun phoneName(application: Application): String =
            runCatching { Settings.Global.getString(application.contentResolver, Settings.Global.DEVICE_NAME) }.getOrNull()
                ?.takeIf { it.isNotBlank() } ?: Build.MODEL ?: "Phone"
    }
}
