package com.genymobile.scrcpy.util;

import com.genymobile.scrcpy.BuildConfig;
import com.genymobile.scrcpy.Options;
import com.genymobile.scrcpy.display.DisplayInfo;
import com.genymobile.scrcpy.model.Size;

import org.junit.Assert;
import org.junit.Test;

public class DisplayDescriptionTest {
    @Test
    public void desktopCatalogIsAnExplicitListOnlyMode() {
        Options options = Options.parse(BuildConfig.VERSION_NAME, "list_apps=desktop");
        Assert.assertTrue(options.getList());
        Assert.assertTrue(options.getDesktopCatalog());
        Assert.assertFalse(Options.parse(BuildConfig.VERSION_NAME, "list_apps=true").getDesktopCatalog());
    }

    @Test
    public void virtualDisplayNameDefaultsToScrcpyAndPreservesCustomName() {
        Assert.assertEquals("scrcpy", Options.parse(BuildConfig.VERSION_NAME).getVDName());
        Options options = Options.parse(BuildConfig.VERSION_NAME, "new_display=800x600/320", "vd_name=Desktop = 2");
        Assert.assertEquals("Desktop = 2", options.getVDName());
    }

    @Test(expected = IllegalArgumentException.class)
    public void rejectsEmptyName() {
        Options.parse(BuildConfig.VERSION_NAME, "vd_name=");
    }

    @Test
    public void includesDensityTypeAndName() {
        DisplayInfo info = new DisplayInfo(2, new Size(800, 600), 0, 0, 0, 320, DisplayInfo.TYPE_VIRTUAL, "Desktop", "synthetic");
        Assert.assertEquals("800x600 320dpi, virtual, \"Desktop\"", LogUtils.buildDisplayDescription(info));
    }

    @Test
    public void omitsUnavailableFieldsAndPlaceholderDensity() {
        DisplayInfo info = new DisplayInfo(2, new Size(800, 600), 0, 0, 0, 1, DisplayInfo.TYPE_UNKNOWN, null, null);
        Assert.assertEquals("800x600", LogUtils.buildDisplayDescription(info));
    }
}
