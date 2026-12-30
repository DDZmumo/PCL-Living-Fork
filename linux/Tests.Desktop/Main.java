// SPDX-License-Identifier: MPL-2.0
// A test JVM, without any game code or account credentials.
package net.minecraft.client.main;

import java.nio.file.*;
import java.util.List;

public final class Main {
    public static void main(String[] args) throws Exception {
        var options = List.of(args);
        if (!options.contains("--demo") || !options.contains("--disableMultiplayer") ||
                !Files.isSameFile(Path.of(""), Path.of(options.get(options.indexOf("--gameDir") + 1))) ||
                !options.contains("世界 한 \ud83c\udf0d")) throw new IllegalArgumentException("transport");
        var mode = Files.readString(Path.of("mode"));
        System.out.println("fixture-args-ok " + mode);
        if (mode.equals("early")) return;
        if (mode.equals("cancel")) {
            Thread.sleep(30000);
            throw new IllegalStateException("cancellation was not delivered");
        }
        System.out.println("Created: 32x32 textures/test-atlas");
        Thread.sleep(850);
        if (mode.equals("crash")) System.exit(42);
    }
}
