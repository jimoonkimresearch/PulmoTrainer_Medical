package com.playlab.pulmo;

import android.app.Activity;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.provider.DocumentsContract;
import android.provider.MediaStore;
import android.util.Log;
import androidx.annotation.Keep;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.OutputStream;

/**
 * Save a completed export to the primary Download directory. Only the fallback
 * needs an Activity to receive the Storage Access Framework result.
 */
@Keep
public final class ClinicalExportActivity extends Activity {
    private static final int CREATE_ZIP = 710;
    private static final int PENDING = 0, DOWNLOADED = 1, CANCELLED = 2, SAVED_ELSEWHERE = 3, FAILED = -1;
    private static volatile int result = FAILED;
    private static File source;

    public static synchronized void begin(Activity host, String path, String name) {
        if (result == PENDING) throw new IllegalStateException("Export already in progress");
        File archive = new File(path);
        if (!archive.isFile() || archive.length() == 0) throw new IllegalArgumentException("Missing ZIP");
        source = archive;
        result = PENDING;
        if (Build.VERSION.SDK_INT >= 29) {
            ContentResolver resolver = host.getApplicationContext().getContentResolver();
            new Thread(() -> {
                if (saveDownload(resolver, archive, name)) complete(DOWNLOADED);
                else openPicker(host, name);
            }, "PulmoDownload").start();
        } else {
            openPicker(host, name);
        }
    }

    private static boolean saveDownload(ContentResolver resolver, File archive, String name) {
        Uri item = null;
        try {
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
            values.put(MediaStore.MediaColumns.MIME_TYPE, "application/zip");
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/");
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);
            item = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
            if (item == null) return false;
            copy(resolver, archive, item);
            // Publish only after all bytes, including the ZIP directory, have closed.
            ContentValues publish = new ContentValues();
            publish.put(MediaStore.MediaColumns.IS_PENDING, 0);
            if (resolver.update(item, publish, null, null) != 1)
                throw new IOException("Download was not published");
            return true;
        } catch (IOException | RuntimeException error) {
            if (item != null) {
                try { resolver.delete(item, null, null); }
                catch (RuntimeException ignored) { Log.w("PulmoTrainer", "Pending export cleanup failed"); }
            }
            Log.w("PulmoTrainer", "Downloads unavailable; using the system save dialog");
            return false;
        }
    }

    private static void openPicker(Activity host, String name) {
        host.runOnUiThread(() -> {
            try {
                if (host.isFinishing() || host.isDestroyed()) {
                    complete(FAILED);
                    return;
                }
                host.startActivity(new Intent(host, ClinicalExportActivity.class)
                        .putExtra(Intent.EXTRA_TITLE, name));
            } catch (RuntimeException ex) {
                complete(FAILED);
            }
        });
    }

    public static int poll() { return result; }

    private static synchronized void complete(int status) {
        source = null;
        result = status;
        if (status == FAILED) Log.e("PulmoTrainer", "Could not save the study archive");
    }

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        // Never replay a picker after process death; the user can export again.
        if (result != PENDING || source == null) {
            finish();
            return;
        }
        if (state != null) return; // The system restores the existing picker.

        Intent intent = new Intent(Intent.ACTION_CREATE_DOCUMENT)
                .addCategory(Intent.CATEGORY_OPENABLE)
                .setType("application/zip")
                .putExtra(Intent.EXTRA_LOCAL_ONLY, true)
                .putExtra(DocumentsContract.EXTRA_INITIAL_URI, DocumentsContract.buildDocumentUri(
                        "com.android.externalstorage.documents", "primary:" + Environment.DIRECTORY_DOWNLOADS))
                .putExtra(Intent.EXTRA_TITLE, getIntent().getStringExtra(Intent.EXTRA_TITLE));
        try {
            startActivityForResult(intent, CREATE_ZIP);
        } catch (RuntimeException ex) {
            complete(FAILED);
            finish();
        }
    }

    @Override protected void onActivityResult(int request, int status, Intent data) {
        super.onActivityResult(request, status, data);
        if (request != CREATE_ZIP) return;
        File archive = source;
        Uri destination = data == null ? null : data.getData();
        if (status == RESULT_CANCELED) {
            complete(CANCELLED);
        } else if (status != RESULT_OK || archive == null || destination == null
                || !ContentResolver.SCHEME_CONTENT.equals(destination.getScheme())) {
            complete(FAILED);
        } else {
            ContentResolver resolver = getApplicationContext().getContentResolver();
            new Thread(() -> {
                try {
                    copy(resolver, archive, destination);
                    complete(SAVED_ELSEWHERE);
                } catch (IOException | RuntimeException ex) {
                    complete(FAILED);
                }
            }, "PulmoExport").start();
        }
        finish();
    }

    private static void copy(ContentResolver resolver, File archive, Uri destination) throws IOException {
        try (FileInputStream input = new FileInputStream(archive);
             OutputStream output = resolver.openOutputStream(destination, "wt")) {
            if (output == null) throw new IOException("Provider unavailable");
            byte[] buffer = new byte[128 * 1024];
            long written = 0;
            int count;
            while ((count = input.read(buffer)) != -1) {
                output.write(buffer, 0, count);
                written += count;
            }
            output.flush();
            if (written == 0 || written != archive.length()) throw new IOException("Incomplete archive");
        }
    }
}
