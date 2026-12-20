package io.github.bagofmayo.ambertune.playback

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * Songs with sound settings of their own (the equalizer's "Only this song", as on the PC), by song address: used
 * instead of the settings for every song while those songs play, and marked in song lists. The library keeps them;
 * this is what the player and the screens read (they share the app's process).
 */
object SongSounds {
    private val _own = MutableStateFlow<Map<String, SoundSettings>>(emptyMap())
    val own: StateFlow<Map<String, SoundSettings>> = _own.asStateFlow()

    fun replaceAll(sounds: Map<String, SoundSettings>) {
        _own.value = sounds
    }

    fun set(uri: String, sound: SoundSettings?) {
        _own.value = if (sound == null) _own.value - uri else _own.value + (uri to sound)
    }
}
