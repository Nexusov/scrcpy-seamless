package com.genymobile.scrcpy.audio;

import com.genymobile.scrcpy.AndroidVersions;
import com.genymobile.scrcpy.FakeContext;
import com.genymobile.scrcpy.util.Ln;

import android.annotation.SuppressLint;
import android.annotation.TargetApi;
import android.content.Context;
import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioRecord;
import android.media.MediaCodec;
import android.os.Build;

import java.lang.reflect.Method;
import java.nio.ByteBuffer;

public final class AudioPlaybackCapture implements AudioCapture {

    private final boolean keepPlayingOnDevice;
    private final String packageName;

    private Class<?> audioPolicyClass; // android.media.audiopolicy.AudioPolicy.class
    private Object audioPolicy; // instance of hidden class android.media.audiopolicy.AudioPolicy

    private AudioRecord recorder;
    private AudioRecordReader reader;

    public AudioPlaybackCapture(boolean keepPlayingOnDevice, String packageName) {
        this.keepPlayingOnDevice = keepPlayingOnDevice;
        this.packageName = packageName;
    }

    @TargetApi(AndroidVersions.API_33_ANDROID_13)
    @SuppressLint("PrivateApi")
    private AudioRecord createAudioRecord() throws AudioCaptureException {
        // See <https://github.com/Genymobile/scrcpy/issues/4380>
        try {
            Class<?> audioMixingRuleClass = Class.forName("android.media.audiopolicy.AudioMixingRule");
            Class<?> audioMixingRuleBuilderClass = Class.forName("android.media.audiopolicy.AudioMixingRule$Builder");

            // AudioMixingRule.Builder audioMixingRuleBuilder = new AudioMixingRule.Builder();
            Object audioMixingRuleBuilder = audioMixingRuleBuilderClass.getConstructor().newInstance();

            Integer uid = packageName == null ? null : AudioPackage.resolveUid(packageName);
            Object audioMixingRule = AudioPlaybackRule.build(audioMixingRuleBuilder, audioMixingRuleClass, Build.VERSION.SDK_INT,
                    usage -> new AudioAttributes.Builder().setUsage(usage).build(), uid);

            Class<?> audioMixClass = Class.forName("android.media.audiopolicy.AudioMix");
            Class<?> audioMixBuilderClass = Class.forName("android.media.audiopolicy.AudioMix$Builder");

            // AudioMix.Builder audioMixBuilder = new AudioMix.Builder(audioMixingRule);
            Object audioMixBuilder = audioMixBuilderClass.getConstructor(audioMixingRuleClass).newInstance(audioMixingRule);

            // audioMixBuilder.setFormat(createAudioFormat());
            Method setFormat = audioMixBuilder.getClass().getMethod("setFormat", AudioFormat.class);
            setFormat.invoke(audioMixBuilder, AudioConfig.createAudioFormat());

            String routeFlagName = keepPlayingOnDevice ? "ROUTE_FLAG_LOOP_BACK_RENDER" : "ROUTE_FLAG_LOOP_BACK";
            int routeFlags = audioMixClass.getField(routeFlagName).getInt(null);

            // audioMixBuilder.setRouteFlags(routeFlag);
            Method setRouteFlags = audioMixBuilder.getClass().getMethod("setRouteFlags", int.class);
            setRouteFlags.invoke(audioMixBuilder, routeFlags);

            // AudioMix audioMix = audioMixBuilder.build();
            Object audioMix = audioMixBuilderClass.getMethod("build").invoke(audioMixBuilder);

            audioPolicyClass = Class.forName("android.media.audiopolicy.AudioPolicy");
            Class<?> audioPolicyBuilderClass = Class.forName("android.media.audiopolicy.AudioPolicy$Builder");

            // AudioPolicy.Builder audioPolicyBuilder = new AudioPolicy.Builder();
            Object audioPolicyBuilder = audioPolicyBuilderClass.getConstructor(Context.class).newInstance(FakeContext.get());

            // audioPolicyBuilder.addMix(audioMix);
            Method addMixMethod = audioPolicyBuilderClass.getMethod("addMix", audioMixClass);
            addMixMethod.invoke(audioPolicyBuilder, audioMix);

            // AudioPolicy audioPolicy = audioPolicyBuilder.build();
            @SuppressWarnings("checkstyle:HiddenField")
            Object audioPolicy = audioPolicyBuilderClass.getMethod("build").invoke(audioPolicyBuilder);

            // AudioManager.registerAudioPolicyStatic(audioPolicy);
            Method registerAudioPolicyStaticMethod = AudioManager.class.getDeclaredMethod("registerAudioPolicyStatic", audioPolicyClass);
            registerAudioPolicyStaticMethod.setAccessible(true);
            int result = (int) registerAudioPolicyStaticMethod.invoke(null, audioPolicy);
            if (result != 0) {
                throw new RuntimeException("registerAudioPolicy() returned " + result);
            }

            // Keep the AudioPolicy instance to unregister on stop()
            this.audioPolicy = audioPolicy;

            // Package replacement during policy registration must not redirect the capture.
            if (uid != null && AudioPackage.resolveUid(packageName) != uid) {
                throw new IllegalStateException("Application UID changed");
            }

            Method createAudioRecordSink = audioPolicyClass.getMethod("createAudioRecordSink", audioMixClass);
            AudioRecord sink = (AudioRecord) createAudioRecordSink.invoke(audioPolicy, audioMix);
            if (sink == null) {
                throw new IllegalStateException("Playback capture unavailable");
            }
            return sink;
        } catch (Exception e) {
            if (packageName != null) {
                Ln.e("Cannot capture the selected app's audio exclusively");
            } else {
                Ln.e("Could not capture audio playback", e);
            }
            throw new AudioCaptureException();
        }
    }

    @Override
    public void checkCompatibility() throws AudioCaptureException {
        if (Build.VERSION.SDK_INT < AndroidVersions.API_33_ANDROID_13) {
            Ln.w("Audio disabled: audio playback capture source not supported before Android 13");
            throw new AudioCaptureException();
        }
    }

    @Override
    public void start() throws AudioCaptureException {
        recorder = createAudioRecord();
        recorder.startRecording();
        reader = new AudioRecordReader(recorder);
    }

    @Override
    public void stop() {
        if (recorder != null) {
            // Will call .stop() if necessary, without throwing an IllegalStateException
            recorder.release();
        }
        if (audioPolicy != null) {
            unregisterAudioPolicy();
        }
    }

    @SuppressLint("PrivateApi")
    private void unregisterAudioPolicy() {
        try {
            // AudioManager.unregisterAudioPolicyAsyncStatic(audioPolicy);
            Method method = AudioManager.class.getDeclaredMethod("unregisterAudioPolicyAsyncStatic", audioPolicyClass);
            method.setAccessible(true);
            method.invoke(null, audioPolicy);
        } catch (ReflectiveOperationException e) {
            Ln.e("Could not unregister audio policy", e);
        }
    }

    @Override
    @TargetApi(AndroidVersions.API_24_ANDROID_7_0)
    public int read(ByteBuffer outDirectBuffer, MediaCodec.BufferInfo outBufferInfo) {
        return reader.read(outDirectBuffer, outBufferInfo);
    }
}
