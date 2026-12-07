// DemoStage phone server: runs on an Android phone over adb and streams its screen to DemoStage.
//
// Started by DemoStage with:
//   adb push demostage-server.jar /data/local/tmp/
//   adb shell CLASSPATH=/data/local/tmp/demostage-server.jar app_process / com.demostage.Server <boxW> <boxH> <quality>
//
// It mirrors the phone's main display into a virtual display that is exactly the size DemoStage
// will draw it at (so the phone's GPU does the scaling), compresses each new frame to JPEG and
// writes it to a local socket that DemoStage reaches through "adb forward".
//
// Protocol (all integers big-endian):
//   server -> PC: "DSM1", then UTF string device name, then frames:
//                 int32 jpegLength, int16 width, int16 height, jpeg bytes
//   PC -> server: 'B' int32 w int32 h      fit the picture inside w x h pixels
//                 'Q' int32 quality         JPEG quality 30..95
//                 'T' int8 action int32 x int32 y   touch; x,y are 0..65535 across the screen; action 0 down 1 up 2 move
//                 'K' int32 keycode         press and release a key (4 back, 3 home, 187 app switch)
//
// No app is installed and nothing on the phone is changed. The server exits when DemoStage disconnects.

package com.demostage;

import android.graphics.Bitmap;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.media.Image;
import android.media.ImageReader;
import android.net.LocalServerSocket;
import android.net.LocalSocket;
import android.os.Build;
import android.os.IBinder;
import android.os.Looper;
import android.os.SystemClock;
import android.view.InputDevice;
import android.view.InputEvent;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;

import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.lang.reflect.Method;
import java.nio.ByteBuffer;

public final class Server {
    static final String SOCKET = "demostage";

    static volatile int boxW = 720, boxH = 1600, quality = 80;
    static volatile boolean resized;
    static volatile boolean running = true;
    static volatile int dispW = 1080, dispH = 2400;   // logical size of the phone screen right now

    public static void main(String[] args) {
        try {
            run(args);
        } catch (Throwable t) {
            System.err.println("ERROR " + t);
            t.printStackTrace();
        }
        System.exit(0);
    }

    static int arg(String[] a, int i, int def) {
        try { return Integer.parseInt(a[i]); } catch (Exception e) { return def; }
    }

    static void run(String[] args) throws Exception {
        boxW = Math.max(16, arg(args, 0, 720));
        boxH = Math.max(16, arg(args, 1, 1600));
        quality = clampQ(arg(args, 2, 80));
        try { Looper.prepareMainLooper(); } catch (Throwable ignored) { }

        LocalServerSocket ss = new LocalServerSocket(SOCKET);
        System.out.println("INFO waiting for DemoStage");
        LocalSocket sock = ss.accept();
        ss.close();
        System.out.println("INFO connected");

        final DataInputStream in = new DataInputStream(sock.getInputStream());
        DataOutputStream out = new DataOutputStream(new BufferedOutputStream(sock.getOutputStream(), 1 << 16));
        out.writeBytes("DSM1");
        out.writeUTF((Build.MANUFACTURER + " " + Build.MODEL).trim());
        out.flush();

        Thread reader = new Thread(new Runnable() {
            public void run() { readCommands(in); }
        }, "demostage-input");
        reader.setDaemon(true);
        reader.start();

        Capture cap = null;
        int dw = 0, dh = 0;
        long lastCheck = 0;
        ByteArrayOutputStream jpg = new ByteArrayOutputStream(1 << 18);
        Bitmap bmp = null;
        ByteBuffer tight = null;
        try {
            while (running) {
                long now = SystemClock.uptimeMillis();
                if (cap == null || resized || now - lastCheck > 300) {
                    lastCheck = now;
                    int[] d = displayInfo();
                    dispW = d[0];
                    dispH = d[1];
                    if (cap == null || resized || d[0] != dw || d[1] != dh) {
                        resized = false;
                        dw = d[0];
                        dh = d[1];
                        int[] t = fit(dw, dh, boxW, boxH);
                        if (cap != null) cap.release();
                        cap = new Capture(t[0], t[1], dw, dh, d[2]);
                        System.out.println("INFO capture " + t[0] + "x" + t[1] + " of " + dw + "x" + dh + " via " + cap.how);
                    }
                }
                Image img = cap.reader.acquireLatestImage();
                if (img == null) {
                    Thread.sleep(3);
                    continue;
                }
                int w = img.getWidth(), h = img.getHeight();
                Image.Plane p = img.getPlanes()[0];
                ByteBuffer buf = p.getBuffer();
                int ps = p.getPixelStride(), rs = p.getRowStride();
                if (bmp == null || bmp.getWidth() != w || bmp.getHeight() != h) {
                    if (bmp != null) bmp.recycle();
                    bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
                }
                if (rs == w * ps) {
                    buf.rewind();
                    bmp.copyPixelsFromBuffer(buf);
                } else {
                    // Rows are padded: copy them into a tight buffer first.
                    int row = w * ps;
                    if (tight == null || tight.capacity() < row * h) tight = ByteBuffer.allocateDirect(row * h);
                    tight.clear();
                    for (int y = 0; y < h; y++) {
                        buf.limit(y * rs + row);
                        buf.position(y * rs);
                        tight.put(buf);
                    }
                    tight.flip();
                    bmp.copyPixelsFromBuffer(tight);
                }
                img.close();
                jpg.reset();
                bmp.compress(Bitmap.CompressFormat.JPEG, quality, jpg);
                out.writeInt(jpg.size());
                out.writeShort(w);
                out.writeShort(h);
                jpg.writeTo(out);
                out.flush();
            }
        } finally {
            if (cap != null) cap.release();
            try { sock.close(); } catch (Exception ignored) { }
        }
    }

    static int clampQ(int q) { return Math.max(30, Math.min(95, q)); }

    // Largest size with the display's shape that fits in the box, never bigger than the display itself.
    static int[] fit(int dw, int dh, int bw, int bh) {
        double k = Math.min(1.0, Math.min((double) bw / dw, (double) bh / dh));
        int w = Math.max(16, (int) Math.round(dw * k)) & ~1;
        int h = Math.max(16, (int) Math.round(dh * k)) & ~1;
        return new int[] { w, h };
    }

    static void readCommands(DataInputStream in) {
        Input input = new Input();
        try {
            while (true) {
                int c = in.read();
                if (c < 0) break;
                if (c == 'B') {
                    int w = in.readInt(), h = in.readInt();
                    if (w >= 16 && h >= 16 && (w != boxW || h != boxH)) {
                        boxW = w;
                        boxH = h;
                        resized = true;
                    }
                } else if (c == 'Q') {
                    quality = clampQ(in.readInt());
                } else if (c == 'T') {
                    int action = in.readByte();
                    int x = in.readInt(), y = in.readInt();
                    input.touch(action, x * (float) dispW / 65535f, y * (float) dispH / 65535f);
                } else if (c == 'K') {
                    input.key(in.readInt());
                } else {
                    System.err.println("ERROR unknown command " + c);
                    break;
                }
            }
        } catch (Exception e) {
            // DemoStage went away.
        }
        running = false;
    }

    // ---- display ----

    static Object displayManager;

    // Logical width, height and layer stack of display 0, in its current rotation.
    static int[] displayInfo() throws Exception {
        if (displayManager == null) {
            IBinder b = (IBinder) Class.forName("android.os.ServiceManager").getMethod("getService", String.class).invoke(null, "display");
            displayManager = Class.forName("android.hardware.display.IDisplayManager$Stub").getMethod("asInterface", IBinder.class).invoke(null, b);
        }
        Object di = displayManager.getClass().getMethod("getDisplayInfo", int.class).invoke(displayManager, 0);
        Class<?> c = di.getClass();
        return new int[] { c.getField("logicalWidth").getInt(di), c.getField("logicalHeight").getInt(di), c.getField("layerStack").getInt(di) };
    }

    static final class Capture {
        final ImageReader reader;
        Object virtualDisplay;   // android.hardware.display.VirtualDisplay (Android 14 and later)
        IBinder token;           // SurfaceControl display (older Android)
        String how;

        Capture(int w, int h, int dw, int dh, int layerStack) throws Exception {
            reader = ImageReader.newInstance(w, h, PixelFormat.RGBA_8888, 2);
            Surface surface = reader.getSurface();
            Exception first = null;
            try {
                Method m = Class.forName("android.hardware.display.DisplayManager")
                        .getMethod("createVirtualDisplay", String.class, int.class, int.class, int.class, Surface.class);
                virtualDisplay = m.invoke(null, "demostage", w, h, 0, surface);
                how = "DisplayManager";
                return;
            } catch (Exception e) {
                first = e;
            }
            try {
                Class<?> sc = Class.forName("android.view.SurfaceControl");
                boolean secure = Build.VERSION.SDK_INT < 30 || (Build.VERSION.SDK_INT == 30 && !"S".equals(Build.VERSION.CODENAME));
                token = (IBinder) sc.getMethod("createDisplay", String.class, boolean.class).invoke(null, "demostage", secure);
                sc.getMethod("openTransaction").invoke(null);
                try {
                    sc.getMethod("setDisplaySurface", IBinder.class, Surface.class).invoke(null, token, surface);
                    sc.getMethod("setDisplayProjection", IBinder.class, int.class, Rect.class, Rect.class)
                            .invoke(null, token, 0, new Rect(0, 0, dw, dh), new Rect(0, 0, w, h));
                    sc.getMethod("setDisplayLayerStack", IBinder.class, int.class).invoke(null, token, layerStack);
                } finally {
                    sc.getMethod("closeTransaction").invoke(null);
                }
                how = "SurfaceControl";
            } catch (Exception e) {
                reader.close();
                System.err.println("ERROR DisplayManager: " + first);
                throw e;
            }
        }

        void release() {
            try {
                if (virtualDisplay != null) virtualDisplay.getClass().getMethod("release").invoke(virtualDisplay);
                if (token != null) Class.forName("android.view.SurfaceControl").getMethod("destroyDisplay", IBinder.class).invoke(null, token);
            } catch (Exception e) {
                System.err.println("ERROR release: " + e);
            }
            reader.close();
        }
    }

    // ---- input ----

    static final class Input {
        Object manager;
        Method inject;
        long downTime;

        boolean ready() {
            if (inject != null) return true;
            String[] names = { "android.hardware.input.InputManagerGlobal", "android.hardware.input.InputManager" };
            for (String n : names) {
                try {
                    Class<?> c = Class.forName(n);
                    manager = c.getMethod("getInstance").invoke(null);
                    inject = c.getMethod("injectInputEvent", InputEvent.class, int.class);
                    return true;
                } catch (Exception ignored) { }
            }
            System.err.println("ERROR input injection not available");
            return false;
        }

        void send(InputEvent e) {
            try { inject.invoke(manager, e, 0); } catch (Exception ex) { System.err.println("ERROR inject: " + ex); }
        }

        void touch(int action, float x, float y) {
            if (!ready()) return;
            long now = SystemClock.uptimeMillis();
            int a = action == 0 ? MotionEvent.ACTION_DOWN : action == 1 ? MotionEvent.ACTION_UP : MotionEvent.ACTION_MOVE;
            if (a == MotionEvent.ACTION_DOWN) downTime = now;
            MotionEvent e = MotionEvent.obtain(downTime, now, a, x, y, 0);
            e.setSource(InputDevice.SOURCE_TOUCHSCREEN);
            send(e);
            e.recycle();
        }

        void key(int code) {
            if (!ready()) return;
            long now = SystemClock.uptimeMillis();
            KeyEvent down = new KeyEvent(now, now, KeyEvent.ACTION_DOWN, code, 0, 0, -1, 0, 0, InputDevice.SOURCE_KEYBOARD);
            KeyEvent up = new KeyEvent(now, now, KeyEvent.ACTION_UP, code, 0, 0, -1, 0, 0, InputDevice.SOURCE_KEYBOARD);
            send(down);
            send(up);
        }
    }
}
