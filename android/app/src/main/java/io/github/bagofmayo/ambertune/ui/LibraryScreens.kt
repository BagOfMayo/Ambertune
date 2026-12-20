package io.github.bagofmayo.ambertune.ui

import android.net.Uri
import android.provider.DocumentsContract
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.LibraryViewModel
import io.github.bagofmayo.ambertune.library.ScanStatus
import io.github.bagofmayo.ambertune.playback.PlayerViewModel

/** The app's screens, picked by where the library stands. */
@Composable
fun AmbertuneApp(library: LibraryViewModel, player: PlayerViewModel, openPlayerRequests: Int = 0, pairing: io.github.bagofmayo.ambertune.pairing.PairingViewModel? = null) {
    val state by library.state.collectAsStateWithLifecycle()

    // Android's folder picker, opened at the phone's Music folder.
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { tree ->
        if (tree != null) library.chooseFolder(tree)
    }
    val chooseFolder = { picker.launch(MUSIC_FOLDER) }

    when {
        !state.loaded -> Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {}
        state.folderName == null -> WelcomeScreen(onChooseFolder = chooseFolder)
        state.songs.isEmpty() -> when (val scan = state.scan) {
            ScanStatus.FolderMissing -> MessageScreen(
                title = null,
                text = stringResource(R.string.folder_missing),
                button = stringResource(R.string.choose_folder),
                onButton = chooseFolder,
            )
            // An empty folder is fine (songs can come later, from the PC too): the app opens, and the Songs tab says so.
            ScanStatus.Idle -> MainScreen(library, player, openPlayerRequests, chooseFolder, pairing)
            else -> ScanningScreen(scan)
        }
        else -> MainScreen(library, player, openPlayerRequests, chooseFolder, pairing)
    }
}

/** Where the folder picker opens: the phone's Music folder (the user can go anywhere from there). */
private val MUSIC_FOLDER: Uri =
    DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", "primary:Music")

/** The first look through a new music folder, before any song is in the library. */
@Composable
fun ScanningScreen(scan: ScanStatus, modifier: Modifier = Modifier) {
    CenteredColumn(modifier) {
        if (scan is ScanStatus.Reading && scan.total > 0) {
            Text(
                stringResource(R.string.reading_songs, scan.done, scan.total),
                style = MaterialTheme.typography.titleMedium,
                color = MaterialTheme.colorScheme.onBackground,
            )
            Spacer(Modifier.height(16.dp))
            LinearProgressIndicator(
                progress = { scan.done.toFloat() / scan.total },
                modifier = Modifier.fillMaxWidth().widthIn(max = 320.dp),
                drawStopIndicator = {},
            )
        } else {
            CircularProgressIndicator(Modifier.size(40.dp))
            Spacer(Modifier.height(20.dp))
            Text(
                stringResource(R.string.looking_for_songs),
                style = MaterialTheme.typography.titleMedium,
                color = MaterialTheme.colorScheme.onBackground,
            )
        }
        Spacer(Modifier.height(16.dp))
        Text(
            stringResource(R.string.first_scan_hint),
            style = MaterialTheme.typography.bodyMedium,
            textAlign = TextAlign.Center,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.widthIn(max = 320.dp),
        )
    }
}

/** A message in the middle of the screen with a button, e.g. "No songs in Music". */
@Composable
fun MessageScreen(title: String?, text: String, button: String, onButton: () -> Unit, modifier: Modifier = Modifier) {
    CenteredColumn(modifier) {
        Icon(
            painterResource(R.drawable.ic_folder),
            null,
            tint = MaterialTheme.colorScheme.primary,
            modifier = Modifier.size(56.dp),
        )
        Spacer(Modifier.height(20.dp))
        if (title != null) {
            Text(
                title,
                style = MaterialTheme.typography.titleLarge,
                fontWeight = FontWeight.SemiBold,
                textAlign = TextAlign.Center,
                color = MaterialTheme.colorScheme.onBackground,
            )
            Spacer(Modifier.height(10.dp))
        }
        Text(
            text,
            style = MaterialTheme.typography.bodyMedium,
            textAlign = TextAlign.Center,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.widthIn(max = 340.dp),
        )
        Spacer(Modifier.height(28.dp))
        OutlinedButton(onClick = onButton) {
            Icon(painterResource(R.drawable.ic_folder), null, Modifier.size(18.dp))
            Spacer(Modifier.size(8.dp))
            Text(button)
        }
    }
}

@Composable
private fun CenteredColumn(modifier: Modifier, content: @Composable () -> Unit) {
    Surface(modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        Column(
            Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 32.dp),
            verticalArrangement = Arrangement.Center,
            horizontalAlignment = Alignment.CenterHorizontally,
        ) { content() }
    }
}
