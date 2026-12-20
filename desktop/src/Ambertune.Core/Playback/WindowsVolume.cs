using NAudio.CoreAudioApi;

namespace Ambertune.Core.Playback;

/// <summary>How far Windows turns Ambertune's sound down before it reaches the speakers.</summary>
public static class WindowsVolume
{
    /// <summary>
    /// In dB (0 = not at all, -30 = much quieter): the speakers' volume in Windows plus Ambertune's own slider in the
    /// volume mixer. Mute isn't counted (unmuting brings the same sound back). 0 when it can't be read.
    /// </summary>
    public static double TurnedDownDb()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            double decibels = Math.Min(0f, device.AudioEndpointVolume.MasterVolumeLevel);
            decibels += AppSliderDb(device);
            return double.IsFinite(decibels) ? decibels : 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return 0; // no speakers, or Windows' audio service isn't running
        }
    }

    // Ambertune's slider in Windows' volume mixer (0 when it's at the top or can't be read).
    private static double AppSliderDb(MMDevice device)
    {
        try
        {
            var pid = (uint)Environment.ProcessId;
            using var sessions = device.AudioSessionManager.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.GetProcessID == pid)
                {
                    var level = session.SimpleAudioVolume.Volume;
                    return level is > 0 and < 1 ? 20 * Math.Log10(level) : 0;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }

        return 0;
    }
}
