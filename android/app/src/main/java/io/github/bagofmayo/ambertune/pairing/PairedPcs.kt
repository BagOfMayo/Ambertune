package io.github.bagofmayo.ambertune.pairing

import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/** A PC this phone is paired with: where it was last, its certificate, and the phone's token for it. */
data class PairedPc(
    val id: String,
    val name: String,
    val addresses: List<String>,
    val port: Int,
    val fingerprint: String,
    val token: String,
    val paired: Long,
    val lastSeen: Long? = null,
)

/**
 * The PCs this phone is paired with, and the phone's own id, in the app's private folder (`files/pairing`), which no
 * other app can read. Android doesn't copy it anywhere (the app's data isn't backed up).
 */
class PairedPcs(private val folder: File) {
    private val file = File(folder, "pcs.json")
    private val idFile = File(folder, "phone-id")

    /** This phone's id (made once). */
    @get:Synchronized
    val phoneId: String
        get() {
            idFile.takeIf { it.isFile }?.readText()?.trim()?.takeIf { it.isNotEmpty() }?.let { return it }
            folder.mkdirs()
            return PairingProtocol.newId().also { write(idFile, it) }
        }

    @Synchronized
    fun all(): List<PairedPc> = runCatching {
        if (!file.isFile) return emptyList()
        val array = JSONArray(file.readText())
        (0 until array.length()).map { i ->
            val o = array.getJSONObject(i)
            PairedPc(
                o.getString("id"), o.getString("name"),
                o.getJSONArray("addresses").let { a -> (0 until a.length()).map { a.getString(it) } },
                o.getInt("port"), o.getString("fingerprint"), o.getString("token"), o.getLong("paired"),
                if (o.has("lastSeen")) o.getLong("lastSeen") else null,
            )
        }
    }.getOrElse {
        io.github.bagofmayo.ambertune.AppLog.warn("The paired PCs couldn't be read", it)
        emptyList()
    }

    /** Adds or replaces a PC (by its id). */
    @Synchronized
    fun save(pc: PairedPc) = writeAll(all().filter { it.id != pc.id } + pc)

    @Synchronized
    fun remove(id: String) = writeAll(all().filter { it.id != id })

    private fun writeAll(pcs: List<PairedPc>) {
        folder.mkdirs()
        val array = JSONArray()
        for (pc in pcs) {
            array.put(
                JSONObject()
                    .put("id", pc.id).put("name", pc.name).put("addresses", JSONArray(pc.addresses)).put("port", pc.port)
                    .put("fingerprint", pc.fingerprint).put("token", pc.token).put("paired", pc.paired)
                    .apply { pc.lastSeen?.let { put("lastSeen", it) } },
            )
        }
        write(file, array.toString())
    }

    private fun write(target: File, text: String) {
        val temporary = File(target.parentFile, target.name + ".partial")
        temporary.writeText(text)
        if (!temporary.renameTo(target)) {
            target.delete()
            temporary.renameTo(target)
        }
    }
}
