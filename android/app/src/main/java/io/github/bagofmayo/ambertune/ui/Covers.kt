package io.github.bagofmayo.ambertune.ui

import android.graphics.BitmapFactory
import android.util.LruCache
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.CoverStore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** The small covers the lists have shown lately, kept in memory so scrolling back doesn't load them again. */
object CoverCache {
    private val small = LruCache<String, ImageBitmap>(400)

    fun cached(name: String): ImageBitmap? = small.get(name)

    /** Loads a small cover from the cover store (call it away from the screen's thread). */
    fun load(store: CoverStore, name: String): ImageBitmap? {
        small.get(name)?.let { return it }
        val bitmap = BitmapFactory.decodeFile(store.smallFile(name).path)?.asImageBitmap() ?: return null
        small.put(name, bitmap)
        return bitmap
    }
}

/** A song's small cover, or a music note on a plain tile when it has none. */
@Composable
fun SmallCover(name: String, store: CoverStore?, modifier: Modifier = Modifier, size: Dp = 48.dp) {
    val bitmap by produceState(initialValue = CoverCache.cached(name), name, store) {
        // A new name (the mini player's next song) replaces the old picture: the old one isn't kept.
        value = CoverCache.cached(name)
        if (value == null && name.isNotEmpty() && store != null) {
            value = withContext(Dispatchers.IO) { CoverCache.load(store, name) }
        }
    }
    val shape = RoundedCornerShape(6.dp)
    Box(
        modifier
            .size(size)
            .clip(shape)
            .background(MaterialTheme.colorScheme.surfaceContainerHigh),
        contentAlignment = Alignment.Center,
    ) {
        val image = bitmap
        if (image != null) {
            Image(
                bitmap = image,
                contentDescription = stringResource(R.string.cover_description),
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize(),
            )
        } else {
            Icon(
                painter = painterResource(R.drawable.ic_music_note),
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.6f),
                modifier = Modifier.size(size * 0.5f),
            )
        }
    }
}

/** The covers album tiles and page headers have shown lately: the big picture at half size, sharp on a tile. */
object TileCovers {
    private val tiles = LruCache<String, ImageBitmap>(80)

    fun cached(name: String): ImageBitmap? = tiles.get(name)

    /** Loads a tile cover (call it away from the screen's thread); the small picture when there's no big one. */
    fun load(store: CoverStore, name: String): ImageBitmap? {
        tiles.get(name)?.let { return it }
        val options = BitmapFactory.Options().apply { inSampleSize = 2 }
        val bitmap = (BitmapFactory.decodeFile(store.bigFile(name).path, options) ?: BitmapFactory.decodeFile(store.smallFile(name).path))
            ?.asImageBitmap() ?: return null
        tiles.put(name, bitmap)
        return bitmap
    }
}

/**
 * A cover for album tiles, playlist and artist pictures and page headers, filling its space; a music note (or
 * [placeholder]) on a plain tile when there's none. [shape] rounds it (a circle for artists).
 */
@Composable
fun TileCover(
    name: String,
    store: CoverStore?,
    modifier: Modifier = Modifier,
    shape: androidx.compose.ui.graphics.Shape = RoundedCornerShape(10.dp),
    placeholder: Int = R.drawable.ic_music_note,
) {
    val bitmap by produceState(initialValue = TileCovers.cached(name), name, store) {
        value = TileCovers.cached(name)
        if (value == null && name.isNotEmpty() && store != null) {
            value = withContext(Dispatchers.IO) { TileCovers.load(store, name) }
        }
    }
    Box(modifier.clip(shape).background(MaterialTheme.colorScheme.surfaceContainerHigh), contentAlignment = Alignment.Center) {
        val image = bitmap
        if (image != null) {
            Image(image, stringResource(R.string.cover_description), Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        } else {
            Icon(
                painterResource(placeholder),
                null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.55f),
                modifier = Modifier.fillMaxSize(0.4f),
            )
        }
    }
}
