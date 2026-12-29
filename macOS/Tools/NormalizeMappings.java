// SPDX-License-Identifier: MPL-2.0
package org.pcllf.macos;

import java.io.InputStream;
import java.nio.file.Files;
import java.nio.file.Path;

// Use the exact srgutils supplied by this Forge release. The build never
// links against a second, potentially incompatible copy of that library.
public final class NormalizeMappings {
    public static void main(String[] args) throws ReflectiveOperationException, java.io.IOException {
        if (args.length != 2) throw new IllegalArgumentException("Expected input and output files");
        Class<?> mapping = Class.forName("net.minecraftforge.srgutils.IMappingFile");
        Class<?> format = Class.forName("net.minecraftforge.srgutils.IMappingFile$Format");
        try (InputStream source = Files.newInputStream(Path.of(args[0]))) {
            Object value = mapping.getMethod("load", InputStream.class).invoke(null, source);
            Object target = format.getField("TSRG").get(null);
            mapping.getMethod("write", Path.class, format, boolean.class)
                   .invoke(value, Path.of(args[1]), target, false);
        }
    }
}
