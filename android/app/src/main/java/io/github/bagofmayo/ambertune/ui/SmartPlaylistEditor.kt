package io.github.bagofmayo.ambertune.ui

import android.content.res.Resources
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedCard
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.foundation.selection.toggleable
import androidx.compose.ui.draw.clip
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.SmartField
import io.github.bagofmayo.ambertune.library.SmartOperator
import io.github.bagofmayo.ambertune.library.SmartOrder
import io.github.bagofmayo.ambertune.library.SmartPlaylists
import io.github.bagofmayo.ambertune.library.SmartPlaylists.FieldKind
import io.github.bagofmayo.ambertune.library.SmartRule
import io.github.bagofmayo.ambertune.library.SmartRules
import java.util.Locale

/** A smart playlist's rules in words, as on the PC (SmartRuleText). */
object SmartRuleText {
    /** The fields in the order the editor lists them. */
    val FIELDS = listOf(
        SmartField.Title, SmartField.Artist, SmartField.Album, SmartField.Genre, SmartField.Year, SmartField.Rating, SmartField.Liked,
        SmartField.Plays, SmartField.TimePlayed, SmartField.LastPlayed, SmartField.Added, SmartField.Length, SmartField.FileType,
    )

    val ORDERS = listOf(
        SmartOrder.Artist, SmartOrder.Title, SmartOrder.Album, SmartOrder.MostPlayed, SmartOrder.LeastPlayed,
        SmartOrder.MostTimePlayed, SmartOrder.LeastTimePlayed, SmartOrder.LastPlayed,
        SmartOrder.RecentlyAdded, SmartOrder.HighestRated, SmartOrder.Newest, SmartOrder.Oldest, SmartOrder.Longest, SmartOrder.Shortest,
        SmartOrder.Random,
    )

    fun field(field: SmartField): Int = when (field) {
        SmartField.Title -> R.string.smart_title
        SmartField.Artist -> R.string.smart_artist
        SmartField.Album -> R.string.smart_album
        SmartField.Genre -> R.string.smart_genre
        SmartField.Year -> R.string.smart_year
        SmartField.Rating -> R.string.smart_rating
        SmartField.Liked -> R.string.smart_liked
        SmartField.Plays -> R.string.smart_plays
        SmartField.TimePlayed -> R.string.smart_time_played
        SmartField.LastPlayed -> R.string.smart_last_played
        SmartField.Added -> R.string.smart_added
        SmartField.Length -> R.string.smart_length
        SmartField.FileType -> R.string.smart_file_type
    }

    fun operator(field: SmartField, op: SmartOperator): Int {
        if (SmartPlaylists.kindOf(field) == FieldKind.YesNo) return if (op == SmartOperator.IsNot) R.string.smart_no else R.string.smart_yes
        return when (op) {
            SmartOperator.Contains -> R.string.smart_contains
            SmartOperator.DoesNotContain -> R.string.smart_does_not_contain
            SmartOperator.Is -> R.string.smart_is
            SmartOperator.IsNot -> R.string.smart_is_not
            SmartOperator.StartsWith -> R.string.smart_starts_with
            SmartOperator.AtLeast -> R.string.smart_at_least
            SmartOperator.AtMost -> R.string.smart_at_most
            SmartOperator.Between -> R.string.smart_between
            SmartOperator.InTheLast -> R.string.smart_in_the_last
            SmartOperator.NotInTheLast -> R.string.smart_not_in_the_last
        }
    }

    /** What follows the value box: "stars", "days", "min". */
    fun suffix(field: SmartField): Int? = when (SmartPlaylists.kindOf(field)) {
        FieldKind.Rating -> R.string.smart_stars
        FieldKind.Days -> R.string.smart_days
        FieldKind.Length -> R.string.smart_min
        else -> null
    }

    fun hint(field: SmartField): String = when (field) {
        SmartField.Year -> "1999"
        SmartField.Rating -> "4"
        SmartField.Plays -> "5"
        SmartField.TimePlayed -> "60"
        SmartField.LastPlayed, SmartField.Added -> "30"
        SmartField.Length -> "3:30"
        SmartField.FileType -> "MP3"
        SmartField.Genre -> "Rock"
        SmartField.Title -> "Love"
        else -> ""
    }

    fun problem(field: SmartField): Int = if (field == SmartField.TimePlayed) R.string.smart_problem_time else when (SmartPlaylists.kindOf(field)) {
        FieldKind.Text -> R.string.smart_problem_text
        FieldKind.FileType -> R.string.smart_problem_file_type
        FieldKind.Rating -> R.string.smart_problem_rating
        FieldKind.Length -> R.string.smart_problem_length
        FieldKind.Days -> R.string.smart_problem_days
        else -> R.string.smart_problem_number
    }

    fun order(order: SmartOrder): Int = when (order) {
        SmartOrder.Title -> R.string.smart_order_title
        SmartOrder.Album -> R.string.smart_order_album
        SmartOrder.MostPlayed -> R.string.smart_order_most_played
        SmartOrder.LeastPlayed -> R.string.smart_order_least_played
        SmartOrder.MostTimePlayed -> R.string.smart_order_most_time
        SmartOrder.LeastTimePlayed -> R.string.smart_order_least_time
        SmartOrder.LastPlayed -> R.string.smart_order_last_played
        SmartOrder.RecentlyAdded -> R.string.smart_order_recently_added
        SmartOrder.HighestRated -> R.string.smart_order_highest_rated
        SmartOrder.Newest -> R.string.smart_order_newest
        SmartOrder.Oldest -> R.string.smart_order_oldest
        SmartOrder.Longest -> R.string.smart_order_longest
        SmartOrder.Shortest -> R.string.smart_order_shortest
        SmartOrder.Random -> R.string.smart_order_random
        SmartOrder.Artist -> R.string.smart_order_artist
    }

    /** "Genre is “Rock” and play count is at least 5 · up to 50 songs · most played first". */
    fun describe(res: Resources, rules: SmartRules): String {
        val used = rules.rules.filter(SmartPlaylists::isComplete).map { rule(res, it) }
        var text = if (used.isEmpty()) res.getString(R.string.smart_every_song) else used.joinToString(res.getString(if (rules.matchAll) R.string.smart_and else R.string.smart_or))
        text = text.replaceFirstChar { it.titlecase(Locale.getDefault()) }
        if (rules.limit != null && rules.limit > 0) text += " · " + res.getQuantityString(R.plurals.smart_up_to, rules.limit, rules.limit)
        return text + " · " + res.getString(order(rules.order)).lowercase(Locale.getDefault())
    }

    fun rule(res: Resources, rule: SmartRule): String {
        val kind = SmartPlaylists.kindOf(rule.field)
        if (kind == FieldKind.YesNo) return res.getString(if (rule.operator == SmartOperator.IsNot) R.string.smart_not_liked else R.string.smart_is_liked)
        val field = res.getString(field(rule.field)).lowercase(Locale.getDefault())
        fun value(v: String): String {
            val t = v.trim()
            return when {
                kind == FieldKind.Length && ':' !in t -> "$t " + res.getString(R.string.smart_min)
                kind == FieldKind.FileType -> t.trimStart('.').uppercase(Locale.ROOT)
                else -> t
            }
        }
        var text = "$field ${res.getString(operator(rule.field, rule.operator))} " + if (kind == FieldKind.Text) "“${value(rule.value)}”" else value(rule.value)
        if (rule.operator == SmartOperator.Between) text += res.getString(R.string.smart_and) + value(rule.value2)
        return when (kind) {
            FieldKind.Rating -> text + " " + res.getString(R.string.smart_stars)
            FieldKind.Days -> text + " " + res.getString(R.string.smart_days)
            else -> text
        }
    }
}

/**
 * Making or editing a smart playlist, as the PC's playlist window: its name (when new), match all or any of the rules,
 * the rules (a field, how it compares, a value), the order, and "only the first N songs". The number of songs that
 * match is shown as the rules change. No rules: every song.
 */
@Composable
fun SmartPlaylistEditor(
    initialName: String?,
    initial: SmartRules,
    count: (SmartRules) -> Int,
    onSave: (name: String, rules: SmartRules) -> Unit,
    onDismiss: () -> Unit,
) {
    var name by rememberSaveable { mutableStateOf(initialName.orEmpty()) }
    var rules by remember { mutableStateOf(initial) }
    var limitText by rememberSaveable { mutableStateOf(initial.limit?.toString() ?: "25") }
    var limited by rememberSaveable { mutableStateOf(initial.limit != null) }
    val res = LocalContext.current.resources
    val colors = MaterialTheme.colorScheme
    val limit = if (limited) limitText.toIntOrNull()?.takeIf { it > 0 } else null
    val result = rules.copy(limit = limit)
    val matching = remember(result) { count(result) }
    val valid = (initialName == null || name.isNotBlank()) && (!limited || limit != null)

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize().testTag("smart editor"), color = colors.background) {
            Column(Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding()) {
                Row(Modifier.fillMaxWidth().height(64.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = onDismiss) { Icon(painterResource(R.drawable.ic_close), stringResource(R.string.cancel)) }
                    Text(
                        stringResource(if (initialName == null) R.string.edit_rules else R.string.new_smart_playlist),
                        style = MaterialTheme.typography.titleLarge,
                        modifier = Modifier.weight(1f).padding(start = 4.dp),
                    )
                    TextButton(onClick = {
                        // A new random order each time the rules are saved with Random, as on the PC.
                        val seed = if (result.order == SmartOrder.Random && (initial.order != SmartOrder.Random || result != initial)) (1..Int.MAX_VALUE).random() else result.seed
                        onSave(name.trim(), result.copy(seed = seed))
                    }, enabled = valid, modifier = Modifier.testTag("smart save")) { Text(stringResource(R.string.save)) }
                }
                // As elsewhere in the app: a tap outside a box, or scrolling, closes the keyboard.
                val focus = androidx.compose.ui.platform.LocalFocusManager.current
                val scroll = rememberScrollState()
                // Only a finger dragging the list closes the keyboard: the scroll that brings a tapped field into view doesn't.
                LaunchedEffect(scroll) { scroll.interactionSource.interactions.collect { if (it is androidx.compose.foundation.interaction.DragInteraction.Start) focus.clearFocus() } }
                Column(
                    Modifier.weight(1f)
                        .pointerInput(Unit) { detectTapGestures { focus.clearFocus() } }
                        .verticalScroll(scroll)
                        .padding(horizontal = 16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    if (initialName != null) {
                        OutlinedTextField(name, { name = it }, label = { Text(stringResource(R.string.playlist_name)) }, singleLine = true, modifier = Modifier.fillMaxWidth().testTag("smart name"))
                    }
                    Text(stringResource(R.string.smart_songs_that_match), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                        SegmentedButton(rules.matchAll, { rules = rules.copy(matchAll = true) }, SegmentedButtonDefaults.itemShape(0, 2)) { Text(stringResource(R.string.smart_all_rules)) }
                        SegmentedButton(!rules.matchAll, { rules = rules.copy(matchAll = false) }, SegmentedButtonDefaults.itemShape(1, 2)) { Text(stringResource(R.string.smart_any_rule)) }
                    }
                    rules.rules.forEachIndexed { i, rule ->
                        RuleCard(
                            rule,
                            onChange = { changed -> rules = rules.copy(rules = rules.rules.toMutableList().also { it[i] = changed }) },
                            onRemove = { rules = rules.copy(rules = rules.rules.toMutableList().also { it.removeAt(i) }) },
                        )
                    }
                    if (rules.rules.isEmpty()) {
                        Text(stringResource(R.string.smart_no_rules), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                    }
                    OutlinedButton(onClick = { rules = rules.copy(rules = rules.rules + SmartRule(SmartField.Genre, SmartOperator.Contains)) }, modifier = Modifier.testTag("add rule")) {
                        Icon(painterResource(R.drawable.ic_add), null)
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.smart_add_rule))
                    }
                    Text(stringResource(R.string.smart_order), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                    Choice(stringResource(SmartRuleText.order(rules.order)), SmartRuleText.ORDERS.map { it to stringResource(SmartRuleText.order(it)) }, Modifier.fillMaxWidth()) {
                        rules = rules.copy(order = it)
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        // The words tick the box too.
                        Row(
                            Modifier.clip(RoundedCornerShape(8.dp)).toggleable(limited, role = androidx.compose.ui.semantics.Role.Checkbox) { limited = it }.padding(end = 4.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Checkbox(limited, null)
                            Text(stringResource(R.string.smart_only_first), style = MaterialTheme.typography.bodyLarge)
                        }
                        Spacer(Modifier.width(8.dp))
                        OutlinedTextField(
                            limitText, { limitText = it.filter(Char::isDigit).take(5) }, enabled = limited, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), modifier = Modifier.width(96.dp),
                        )
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.smart_songs_word), style = MaterialTheme.typography.bodyLarge)
                    }
                    Text(
                        pluralStringResource(R.plurals.smart_matching, matching, matching),
                        style = MaterialTheme.typography.titleMedium,
                        color = colors.primary,
                        modifier = Modifier.testTag("smart count"),
                    )
                    Text(SmartRuleText.describe(res, result), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                    Spacer(Modifier.height(24.dp))
                }
            }
        }
    }
}

@Composable
private fun RuleCard(rule: SmartRule, onChange: (SmartRule) -> Unit, onRemove: () -> Unit) {
    val kind = SmartPlaylists.kindOf(rule.field)
    val colors = MaterialTheme.colorScheme
    OutlinedCard(shape = RoundedCornerShape(12.dp), modifier = Modifier.fillMaxWidth().testTag("rule")) {
        Column(Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Choice(stringResource(SmartRuleText.field(rule.field)), SmartRuleText.FIELDS.map { it to stringResource(SmartRuleText.field(it)) }, Modifier.weight(1f)) { field ->
                    if (field != rule.field) {
                        val sameKind = SmartPlaylists.kindOf(field) == kind
                        onChange(SmartRule(field, if (sameKind) rule.operator else SmartPlaylists.operatorsFor(field).first(), if (sameKind) rule.value else "", if (sameKind) rule.value2 else ""))
                    }
                }
                Choice(
                    stringResource(SmartRuleText.operator(rule.field, rule.operator)),
                    SmartPlaylists.operatorsFor(rule.field).map { it to stringResource(SmartRuleText.operator(rule.field, it)) },
                    Modifier.weight(1f),
                ) { onChange(rule.copy(operator = it)) }
                IconButton(onClick = onRemove) { Icon(painterResource(R.drawable.ic_close), stringResource(R.string.smart_remove_rule)) }
            }
            if (SmartPlaylists.needsValue(rule)) {
                val number = kind != FieldKind.Text && kind != FieldKind.FileType
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    @Composable
                    fun box(value: String, set: (String) -> Unit, modifier: Modifier) {
                        val bad = value.isNotBlank() && !SmartPlaylists.valueOk(rule, value)
                        OutlinedTextField(
                            value, set, singleLine = true, isError = bad,
                            placeholder = { Text(SmartRuleText.hint(rule.field)) },
                            keyboardOptions = KeyboardOptions(keyboardType = if (number && kind != FieldKind.Length) KeyboardType.Decimal else KeyboardType.Text),
                            modifier = modifier.testTag("rule value"),
                        )
                    }
                    box(rule.value, { onChange(rule.copy(value = it)) }, Modifier.weight(1f))
                    if (SmartPlaylists.needsSecondValue(rule)) {
                        Text(stringResource(R.string.smart_and_word))
                        box(rule.value2, { onChange(rule.copy(value2 = it)) }, Modifier.weight(1f))
                    }
                    SmartRuleText.suffix(rule.field)?.let { Text(stringResource(it), color = colors.onSurfaceVariant) }
                }
                if (!SmartPlaylists.isComplete(rule)) {
                    Text(stringResource(SmartRuleText.problem(rule.field)), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                }
            }
        }
    }
}

/** A button showing the current choice; it opens the list. */
@Composable
private fun <T> Choice(current: String, options: List<Pair<T, String>>, modifier: Modifier = Modifier, onPick: (T) -> Unit) {
    var open by remember { mutableStateOf(false) }
    Box(modifier) {
        OutlinedButton(onClick = { open = true }, modifier = Modifier.fillMaxWidth()) {
            Text(current, maxLines = 1, modifier = Modifier.weight(1f, fill = false))
            Icon(painterResource(R.drawable.ic_expand_more), null)
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            for ((value, label) in options) {
                DropdownMenuItem(text = { Text(label) }, onClick = {
                    open = false
                    onPick(value)
                })
            }
        }
    }
}
