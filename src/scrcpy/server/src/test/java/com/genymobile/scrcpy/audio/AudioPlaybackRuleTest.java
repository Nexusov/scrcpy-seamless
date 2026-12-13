package com.genymobile.scrcpy.audio;

import com.genymobile.scrcpy.AndroidVersions;

import android.media.AudioAttributes;
import org.junit.Assert;
import org.junit.Test;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;

public class AudioPlaybackRuleTest {
    public static final class Rule {
        public static final int MIX_ROLE_PLAYERS = 3;
        public static final int RULE_MATCH_ATTRIBUTE_USAGE = 7;
        public static final int RULE_MATCH_UID = 11;
        private final Integer uid;
        private final boolean voiceAllowed;
        private final List<Integer> usages;

        Rule(boolean voiceAllowed, List<Integer> usages, Integer uid) {
            this.uid = uid;
            this.voiceAllowed = voiceAllowed;
            this.usages = new ArrayList<>(usages);
        }
    }

    /** Snapshot on build makes a late mutation observable without Android services. */
    public static final class Builder {
        private final List<Integer> usages = new ArrayList<>();
        private boolean voiceAllowed;
        private boolean denyUid;
        private boolean built;
        private Integer uid;
        private int role;

        public void setTargetMixRole(int value) {
            role = value;
        }

        public void addMixRule(int matchRule, Object attributes) {
            if (matchRule == Rule.RULE_MATCH_UID) {
                if (denyUid) {
                    throw new IllegalArgumentException("UID rules unavailable");
                }
                Assert.assertNull(uid);
                uid = (Integer) attributes;
                return;
            }
            Assert.assertEquals(7, matchRule);
            usages.add((Integer) attributes);
        }

        public void voiceCommunicationCaptureAllowed(boolean allowed) {
            voiceAllowed = allowed;
        }

        public Rule build() {
            built = true;
            return new Rule(voiceAllowed, usages, uid);
        }
    }

    @Test
    public void appliesVoicePermissionBeforeImmutableBuild() throws ReflectiveOperationException {
        Builder builder = new Builder();
        Rule result = (Rule) AudioPlaybackRule.build(builder, Rule.class, AndroidVersions.API_34_ANDROID_14, usage -> usage, null);
        Assert.assertEquals(3, builder.role);
        Assert.assertNull(result.uid);
        Assert.assertTrue(result.voiceAllowed);
    }

    @Test
    public void includesGameAndAllReviewedUsagesExactlyOnce() throws ReflectiveOperationException {
        Rule result = (Rule) AudioPlaybackRule.build(new Builder(), Rule.class, AndroidVersions.API_34_ANDROID_14, usage -> usage, null);
        Assert.assertTrue(result.usages.contains(AudioAttributes.USAGE_GAME));
        Assert.assertTrue(result.usages.contains(AudioAttributes.USAGE_MEDIA));
        Assert.assertTrue(result.usages.contains(AudioAttributes.USAGE_VOICE_COMMUNICATION));
        Assert.assertEquals(13, result.usages.size());
        Assert.assertEquals(13, new HashSet<>(result.usages).size());
    }

    @Test
    public void android13ExcludesVoiceCommunicationWithoutDroppingOtherAudio() throws ReflectiveOperationException {
        Rule result = (Rule) AudioPlaybackRule.build(new Builder(), Rule.class, AndroidVersions.API_33_ANDROID_13, usage -> usage, null);
        Assert.assertFalse(result.voiceAllowed);
        Assert.assertFalse(result.usages.contains(AudioAttributes.USAGE_VOICE_COMMUNICATION));
        Assert.assertTrue(result.usages.contains(AudioAttributes.USAGE_VOICE_COMMUNICATION_SIGNALLING));
        Assert.assertTrue(result.usages.contains(AudioAttributes.USAGE_MEDIA));
        Assert.assertEquals(12, new HashSet<>(result.usages).size());
    }

    @Test
    public void uidMatchAndOrdinaryUsageRulesUseTheSameBuilder() throws ReflectiveOperationException {
        Rule result = (Rule) AudioPlaybackRule.build(new Builder(), Rule.class, AndroidVersions.API_33_ANDROID_13, usage -> usage, 10524);
        Assert.assertEquals(Integer.valueOf(10524), result.uid);
        Assert.assertEquals(12, new HashSet<>(result.usages).size());
    }

    public static final class UsageOnlyRules {
        public static final int MIX_ROLE_PLAYERS = 3;
        public static final int RULE_MATCH_ATTRIBUTE_USAGE = 7;
    }

    @Test
    public void missingUidSupportStopsOnlyFilteredCapture() throws ReflectiveOperationException {
        Builder builder = new Builder();
        Assert.assertThrows(NoSuchFieldException.class,
                () -> AudioPlaybackRule.build(builder, UsageOnlyRules.class, AndroidVersions.API_33_ANDROID_13, usage -> usage, 10524));
        Assert.assertFalse(builder.built);
        AudioPlaybackRule.build(new Builder(), UsageOnlyRules.class, AndroidVersions.API_33_ANDROID_13, usage -> usage, null);
    }

    @Test
    public void failedUidRuleNeverBuildsUnfilteredAudio() {
        Builder builder = new Builder();
        builder.denyUid = true;
        Assert.assertThrows(java.lang.reflect.InvocationTargetException.class,
                () -> AudioPlaybackRule.build(builder, Rule.class, AndroidVersions.API_34_ANDROID_14, usage -> usage, 10524));
        Assert.assertFalse(builder.built);
    }

    @Test(expected = NoSuchMethodException.class)
    public void unavailableFrameworkMethodRemainsAnExplicitFailure() throws ReflectiveOperationException {
        AudioPlaybackRule.build(new Object(), Rule.class, AndroidVersions.API_34_ANDROID_14, usage -> usage, null);
    }
}
