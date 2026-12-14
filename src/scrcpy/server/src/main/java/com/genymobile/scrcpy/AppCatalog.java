package com.genymobile.scrcpy;

import com.genymobile.scrcpy.device.Device;
import com.genymobile.scrcpy.model.DeviceApp;
import com.genymobile.scrcpy.util.Ln;

import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.util.Base64;

import java.nio.charset.StandardCharsets;

final class AppCatalog {
    private static final int SIZE = 24;
    private static final int MAX_ICONS = 512;

    private AppCatalog() {
    }

    static void print() {
        PackageManager pm = FakeContext.get().getPackageManager();
        int count = 0;
        for (DeviceApp app : Device.listApps()) {
            String name = Base64.encodeToString(app.getName().getBytes(StandardCharsets.UTF_8), Base64.NO_WRAP);
            String icon = count < MAX_ICONS ? icon(pm, app.getPackageName()) : "";
            Ln.print("APP1\t" + app.getPackageName() + "\t" + name + "\t" + icon);
            count++;
        }
        Ln.print("END1\t" + count);
    }

    // Fixed BGRA rows avoid passing arbitrary compressed image data to the desktop.
    private static String icon(PackageManager pm, String packageName) {
        Bitmap bitmap = Bitmap.createBitmap(SIZE, SIZE, Bitmap.Config.ARGB_8888);
        try {
            Drawable drawable = pm.getApplicationIcon(packageName);
            drawable.setBounds(0, 0, SIZE, SIZE);
            drawable.draw(new Canvas(bitmap));
            int[] pixels = new int[SIZE * SIZE];
            bitmap.getPixels(pixels, 0, SIZE, 0, 0, SIZE, SIZE);
            byte[] data = new byte[pixels.length * 4];
            for (int i = 0; i < pixels.length; ++i) {
                for (int channel = 0; channel < 4; ++channel) {
                    data[4 * i + channel] = (byte) (pixels[i] >>> (8 * channel));
                }
            }
            return Base64.encodeToString(data, Base64.NO_WRAP);
        } catch (PackageManager.NameNotFoundException | RuntimeException e) {
            return "";
        } finally {
            bitmap.recycle();
        }
    }
}
