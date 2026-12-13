package com.genymobile.scrcpy.audio;

import com.genymobile.scrcpy.AndroidVersions;
import com.genymobile.scrcpy.FakeContext;

import android.annotation.TargetApi;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.os.Process;
import android.os.UserHandle;

/** Resolve on each new capture using the same user context as the app catalog. */
final class AudioPackage {
    private AudioPackage() {
    }

    @TargetApi(AndroidVersions.API_33_ANDROID_13)
    static int resolveUid(String requested) throws PackageManager.NameNotFoundException {
        PackageManager pm = FakeContext.get().getPackageManager();
        PackageInfo info = pm.getPackageInfo(requested, PackageManager.PackageInfoFlags.of(0));
        if (info.applicationInfo == null || !info.applicationInfo.enabled) {
            throw new IllegalArgumentException("Application unavailable");
        }
        int uid = info.applicationInfo.uid;
        if (!Process.isApplicationUid(uid) || !Process.myUserHandle().equals(UserHandle.getUserHandleForUid(uid))) {
            throw new IllegalArgumentException("Not a local application UID");
        }
        verifyOwner(requested, info.packageName, info.sharedUserId, pm.getPackagesForUid(uid));
        return uid;
    }

    static void verifyOwner(String requested, String resolved, String sharedUserId, String[] owners) {
        // Package visibility can hide peers. Reject even an apparently sole owner of a declared shared UID.
        if (!requested.equals(resolved) || sharedUserId != null || owners == null || owners.length != 1 || !requested.equals(owners[0])) {
            throw new IllegalArgumentException("No exclusive package UID");
        }
    }
}
