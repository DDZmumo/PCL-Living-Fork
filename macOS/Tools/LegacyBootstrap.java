// SPDX-License-Identifier: MPL-2.0
package pcllf.mac;

import java.io.DataInputStream;
import java.io.IOException;
import java.lang.reflect.InvocationTargetException;
import java.nio.ByteBuffer;
import java.nio.charset.CodingErrorAction;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

/**
 * Java 8 has no @argument files. Receive the game arguments through the
 * launcher's inherited pipe and invoke one of the two legacy entry points.
 * No file, environment variable or process argument contains a session token.
 */
public final class LegacyBootstrap {
    private LegacyBootstrap() {}

    private static String read(DataInputStream input, int[] remaining) throws IOException {
        int n = input.readInt();
        if (n < 0 || n > 262144 || n > remaining[0]) throw new IOException("Invalid launch frame.");
        remaining[0] -= n;
        byte[] bytes = new byte[n];
        try {
            input.readFully(bytes);
            String value = StandardCharsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes)).toString();
            if (value.indexOf(0) >= 0) throw new IOException("Invalid launch text.");
            return value;
        } finally {
            Arrays.fill(bytes, (byte) 0);
        }
    }

    public static void main(String[] argv) throws Throwable {
        if (argv.length != 0) throw new IOException("Only the launch pipe is supported.");
        DataInputStream input = new DataInputStream(System.in);
        if (input.readInt() != 0x50434c38) throw new IOException("Unknown launch frame.");
        int count = input.readInt();
        if (count < 1 || count > 4096) throw new IOException("Invalid argument count.");
        int[] remaining = {1048576};
        String target = read(input, remaining);
        if (!target.equals("net.minecraft.client.main.Main") && !target.equals("net.minecraft.launchwrapper.Launch"))
            throw new IOException("Unsupported entry point.");
        String[] args = new String[count];
        int tokens = 0;
        for (int i = 0; i < count; ++i) {
            args[i] = read(input, remaining);
            if (args[i].equals("--accessToken")) {
                if (i+1 == count) throw new IOException("Incomplete launch arguments.");
                tokens++;
            }
        }
        if (tokens != 1 || input.read() != -1) throw new IOException("Unexpected launch data.");
        try {
            Class.forName(target).getMethod("main", String[].class).invoke(null, (Object) args);
        } catch (InvocationTargetException error) {
            throw error.getCause();
        } finally {
            Arrays.fill(args, null);
        }
    }
}
