// SPDX-License-Identifier: MPL-2.0
// A test JVM, without any game code or account credentials.
package net.minecraft.client.main;

import java.nio.file.*;
import java.util.List;

public final class Main {
    public static void main(String[] args) throws Exception {
        var options = List.of(args);
        var mode = Files.readString(Path.of("mode"));
        var demo = !mode.equals("offline");
        if (options.contains("--demo") != demo || options.contains("--disableMultiplayer") != demo ||
                !Files.isSameFile(Path.of(""), Path.of(options.get(options.indexOf("--gameDir") + 1))) ||
                !options.contains("世界 한 \ud83c\udf0d")) throw new IllegalArgumentException("transport");
        System.out.println("fixture-args-ok " + mode);
        if (mode.equals("early")) return;
        if (mode.equals("cancel")) {
            Thread.sleep(30000);
            throw new IllegalStateException("cancellation was not delivered");
        }
        System.out.println("Created: 32x32 textures/test-atlas");
        if (mode.equals("logging")) {
            System.out.println("[12:34:56] [main/INFO]: Preparing the spawn area");
            System.out.println("[12:34:57] [Render thread/WARN]: Low memory test");
            System.out.println("[12:34:58] [Worker/ERROR] [example/]: Diagnostic sample");
            System.out.println("    at fixture.Main.run(Main.java:8)");
            System.out.println("[12:34:59] [main/DEBUG]: Viewport 1360x840");
            System.out.println("[12:35:00] [Render thread/INFO]: Ready for logging");
            long end = System.currentTimeMillis() + 24000;
            while (!Files.exists(Path.of("release-log-test")) && System.currentTimeMillis() < end) Thread.sleep(100);
            return;
        }
        if (mode.equals("background")) {
            for (int i = 0; i < 5000; i++) System.out.println("jvm-log-test-" + i);
            System.out.println("fixture-args-ok background");
            long end = System.currentTimeMillis() + 20000;
            while (!Files.exists(Path.of("release-test")) && System.currentTimeMillis() < end) Thread.sleep(100);
            return;
        }
        Thread.sleep(850);
        if (mode.equals("crash")) System.exit(42);
    }
}
