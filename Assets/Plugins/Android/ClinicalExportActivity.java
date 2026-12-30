package com.playlab.pulmo;

import android.app.Activity;
import android.content.ContentResolver;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.util.Log;
import androidx.annotation.Keep;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.OutputStream;

/**
 * An app-private recipient for the Storage Access Framework result.
 * No changes to UnityPlayerActivity, general storage access or retained URI grants.
 */
@Keep
public final class ClinicalExportActivity extends Activity {
    private static final int CREATE_ZIP = 710;
    private static final int PENDING = 0, SUCCESS = 1, CANCELLED = 2, FAILED = -1;
    private static volatile int result = FAILED;
    private static File source;

    public static synchronized void begin(Activity host, String path, String name) {
        if (result == PENDING) throw new IllegalStateException("Export already in progress");
        result = PENDING;
        source = new File(path);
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
            new Thread(() -> copy(resolver, archive, destination), "PulmoExport").start();
        }
        finish();
    }

    private static void copy(ContentResolver resolver, File archive, Uri destination) {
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
        } catch (IOException | RuntimeException ex) {
            complete(FAILED);
            return;
        }
        complete(SUCCESS); // Include provider close failures in the result.
    }
}
