package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R

/** Settings › Help: the tour again, and Report a problem (as on the PC). */
interface HelpActions {
    fun tour()
    fun copyDetails()
    fun shareLog()
    /** A new problem report on GitHub, the details filled in. */
    fun reportProblem()
    /** Ambertune's Discussions on GitHub: questions, ideas and comments. */
    fun sendFeedback()
}

@Composable
fun ColumnScope.HelpOptions(help: HelpActions) {
    val colors = MaterialTheme.colorScheme
    Text(stringResource(R.string.tour_again_title), style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, color = colors.onSurface, modifier = Modifier.padding(top = 8.dp))
    Text(stringResource(R.string.tour_again_text), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
    OutlinedButton(onClick = help::tour, modifier = Modifier.padding(top = 8.dp).testTag("take the tour")) { Text(stringResource(R.string.take_the_tour)) }

    Text(stringResource(R.string.report_problem), style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, color = colors.onSurface, modifier = Modifier.padding(top = 20.dp))
    Text(stringResource(R.string.report_problem_text), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
    FlowRow(Modifier.fillMaxWidth().padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        androidx.compose.material3.Button(onClick = help::reportProblem, modifier = Modifier.testTag("report on github")) { Text(stringResource(R.string.report_problem)) }
        androidx.compose.material3.Button(onClick = help::sendFeedback, modifier = Modifier.testTag("send feedback")) { Text(stringResource(R.string.send_feedback)) }
    }
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedButton(onClick = help::copyDetails, modifier = Modifier.testTag("copy problem details")) { Text(stringResource(R.string.copy_problem_details)) }
        OutlinedButton(onClick = help::shareLog, modifier = Modifier.testTag("share log")) { Text(stringResource(R.string.share_log)) }
    }
    Text(stringResource(R.string.report_problem_privacy), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
    // The open-source works the app uses, and their licences.
    var licences by androidx.compose.runtime.saveable.rememberSaveable { androidx.compose.runtime.mutableStateOf(false) }
    androidx.compose.material3.TextButton(onClick = { licences = true }, modifier = Modifier.padding(top = 4.dp).testTag("open source licences")) {
        Text(stringResource(R.string.open_source_licences))
    }
    if (licences) OpenSourceLicencesPage(onBack = { licences = false })
}
