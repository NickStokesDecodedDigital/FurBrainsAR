package com.furbrains.tts;

import android.content.Context;
import android.os.Bundle;
import android.speech.tts.TextToSpeech;
import android.speech.tts.UtteranceProgressListener;
import android.speech.tts.Voice;

import java.io.File;
import java.util.Locale;
import java.util.Set;

/**
 * Small wrapper around Android's built-in text-to-speech for the Unity game (AndroidTextToSpeech.cs).
 *
 * It writes speech to a WAV file instead of playing it, so Unity can load the file and play it through
 * FurBrainSpeech (which moves Ziara's mouth). Android reports "file finished" through UtteranceProgressListener,
 * an abstract class that Unity's C# side can't implement, so this class listens instead and Unity polls the
 * getters below each frame.
 *
 * Speed and privacy: it prefers Google's speech engine when installed (Samsung's engine, the default on Galaxy
 * phones, is slow at writing files) and always picks an OFFLINE English voice, so the text never goes to a server
 * (network voices are also slow and fail without a good connection).
 *
 * Unity compiles .java files in Assets/Plugins/Android into the app.
 */
public class FurBrainsTts {
    /** Setting up: Android's speech engine is still starting. */
    public static final int STARTING = 0;
    /** Ready to speak. */
    public static final int READY = 1;
    /** The engine couldn't start (e.g. no text-to-speech engine installed). */
    public static final int FAILED = -1;

    /** No file being made. */
    public static final int FILE_IDLE = 0;
    /** A file is being written. */
    public static final int FILE_WORKING = 1;
    /** The file is finished. */
    public static final int FILE_DONE = 2;
    /** Writing the file failed. */
    public static final int FILE_FAILED = -1;

    private static final String GOOGLE_ENGINE = "com.google.android.tts";

    private final TextToSpeech tts;
    // volatile: set on Android's threads, read from Unity's thread.
    private volatile int engineState = STARTING;
    private volatile int fileState = FILE_IDLE;
    private volatile String currentId = "";
    private volatile String voiceName = "(not chosen yet)";

    public FurBrainsTts(Context context) {
        Context app = context.getApplicationContext();
        TextToSpeech.OnInitListener onInit = new TextToSpeech.OnInitListener() {
            @Override
            public void onInit(int status) {
                if (status == TextToSpeech.SUCCESS) {
                    chooseOfflineVoice();
                    engineState = READY;
                } else {
                    engineState = FAILED;
                }
            }
        };
        // Ask for Google's engine; if it isn't installed, Android falls back to the phone's default engine itself.
        tts = new TextToSpeech(app, onInit, GOOGLE_ENGINE);
        tts.setOnUtteranceProgressListener(new UtteranceProgressListener() {
            @Override
            public void onStart(String utteranceId) { }

            @Override
            public void onDone(String utteranceId) {
                if (utteranceId.equals(currentId)) fileState = FILE_DONE;
            }

            @Override
            public void onError(String utteranceId) {
                if (utteranceId.equals(currentId)) fileState = FILE_FAILED;
            }
        });
    }

    /** Picks the best installed, offline English voice (US preferred, then highest quality). */
    private void chooseOfflineVoice() {
        Voice best = null;
        int bestScore = Integer.MIN_VALUE;
        Set<Voice> voices = null;
        try {
            voices = tts.getVoices();
        } catch (Exception ignored) { }
        if (voices != null) {
            for (Voice v : voices) {
                if (v.isNetworkConnectionRequired()) continue;
                Set<String> features = v.getFeatures();
                if (features != null && features.contains(TextToSpeech.Engine.KEY_FEATURE_NOT_INSTALLED)) continue;
                Locale locale = v.getLocale();
                if (locale == null || !"en".equals(locale.getLanguage())) continue;
                int score = v.getQuality() + ("US".equals(locale.getCountry()) ? 1000 : 0);
                if (score > bestScore) {
                    bestScore = score;
                    best = v;
                }
            }
        }
        if (best != null) {
            tts.setVoice(best);
            voiceName = best.getName();
        } else {
            tts.setLanguage(Locale.US);
            voiceName = "(no offline English voice found; using the engine's default)";
        }
    }

    /** STARTING, READY or FAILED. */
    public int getEngineState() { return engineState; }

    /** FILE_IDLE, FILE_WORKING, FILE_DONE or FILE_FAILED, for the last speakToFile call. */
    public int getFileState() { return fileState; }

    /** Which engine and voice are in use, for the game's log. */
    public String getDescription() {
        return "requested engine " + GOOGLE_ENGINE + " (phone default: " + tts.getDefaultEngine() + "), voice "
                + voiceName;
    }

    /**
     * Starts writing {@code text} as speech to a WAV file at {@code path}. Pitch and rate: 1 = normal.
     * Returns false if the engine isn't ready or refused the request.
     */
    public boolean speakToFile(String text, String path, float pitch, float rate) {
        if (engineState != READY) return false;
        currentId = "furbrains-" + System.nanoTime();
        fileState = FILE_WORKING;
        tts.setPitch(pitch);
        tts.setSpeechRate(rate);
        int result = tts.synthesizeToFile(text, new Bundle(), new File(path), currentId);
        if (result != TextToSpeech.SUCCESS) {
            fileState = FILE_FAILED;
            return false;
        }
        return true;
    }

    /** Frees the speech engine. */
    public void shutdown() { tts.shutdown(); }
}
