package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember

/**
 * A new order (sort) keeps the list where it was: the same place from the top, not following the item that was in
 * view (which a lazy list does by itself). Call the returned function just before changing the order; the place is put
 * back once [items] (the list in its new order) arrives.
 */
@Composable
fun keepPlaceOnReorder(state: LazyListState, items: Any?): () -> Unit =
    keepPlace(items, { state.firstVisibleItemIndex to state.firstVisibleItemScrollOffset }) { i, o -> state.scrollToItem(i, o) }

/** The same, for a grid (the Albums tab). */
@Composable
fun keepPlaceOnReorder(state: LazyGridState, items: Any?): () -> Unit =
    keepPlace(items, { state.firstVisibleItemIndex to state.firstVisibleItemScrollOffset }) { i, o -> state.scrollToItem(i, o) }

private class Pending(var place: Pair<Int, Int>? = null)

@Composable
private fun keepPlace(items: Any?, now: () -> Pair<Int, Int>, scrollTo: suspend (Int, Int) -> Unit): () -> Unit {
    val pending = remember { Pending() }
    LaunchedEffect(items) {
        val place = pending.place ?: return@LaunchedEffect
        pending.place = null
        scrollTo(place.first, place.second)
    }
    return { pending.place = now() }
}
