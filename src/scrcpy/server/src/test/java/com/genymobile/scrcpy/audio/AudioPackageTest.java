package com.genymobile.scrcpy.audio;

import com.genymobile.scrcpy.BuildConfig;
import com.genymobile.scrcpy.Options;

import org.junit.Assert;
import org.junit.Test;

public class AudioPackageTest {
    @Test
    public void filteredSourceHasItsOwnWireValue() {
        Options options = Options.parse(BuildConfig.VERSION_NAME, "audio_source=playback:com.example.player");
        Assert.assertEquals(AudioSource.PLAYBACK, options.getAudioSource());
        Assert.assertEquals("com.example.player", options.getAudioPackage());
        Assert.assertNull(Options.parse(BuildConfig.VERSION_NAME, "audio_source=playback").getAudioPackage());
    }

    @Test
    public void rejectsEmptyInvalidOrOverriddenFilters() {
        String source = "audio_source=playback:";
        String[] invalid = {"", "a..b", "2player", "a.", "com.x:a", "com.x;echo", "a\nb", new String(new char[256]).replace('\0', 'a')};
        for (String value : invalid) {
            Assert.assertThrows(IllegalArgumentException.class, () -> Options.parse(BuildConfig.VERSION_NAME, source + value));
        }
        Assert.assertThrows(IllegalArgumentException.class, () -> Options.parse(BuildConfig.VERSION_NAME, source + "a.b", "audio_source=output"));
        Assert.assertThrows(IllegalArgumentException.class, () -> Options.parse(BuildConfig.VERSION_NAME, source + "a.b", "audio=false"));
    }

    @Test
    public void ambiguousUnavailableOrSharedUidIsNotExclusive() {
        String requested = "com.example.player";
        String[] owners = {requested};
        AudioPackage.verifyOwner(requested, requested, null, owners);
        Assert.assertThrows(IllegalArgumentException.class, () -> AudioPackage.verifyOwner(requested, "alias", null, owners));
        Assert.assertThrows(IllegalArgumentException.class, () -> AudioPackage.verifyOwner(requested, requested, "shared", owners));
        String[][] invalid = {null, {}, {"another"}, {requested, "another"}};
        for (String[] entries : invalid) {
            Assert.assertThrows(IllegalArgumentException.class, () -> AudioPackage.verifyOwner(requested, requested, null, entries));
        }
    }
}
