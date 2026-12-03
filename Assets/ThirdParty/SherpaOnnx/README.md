# sherpa-onnx C# wrapper (v2.0.3)

Copied from https://github.com/k2-fsa/sherpa-onnx/tree/v2.0.3/scripts/dotnet
(Apache License 2.0, (c) Xiaomi Corporation). Only the files needed for speech recognition
are included: streaming (`Online*`, used with the streaming Zipformer) and whole-clip
(`Offline*`, used with Moonshine; `OfflineModelConfig` holds every model family's config
struct, so all of those files are needed even though only Moonshine is used).

**One change for Unity (C# 9):** the config structs' parameterless constructors (a C# 10
feature) were turned into a private `X(bool withDefaults)` constructor plus a public static
`X.Create()` that returns the same defaults; the wrapper's own `new XConfig()` calls became
`XConfig.Create()`. Use `OnlineRecognizerConfig.Create()`, never `new OnlineRecognizerConfig()`
(which in C# 9 gives an all-zero struct with null strings). Re-apply this when updating.

These structs are passed straight to the native library, so they must match its version
exactly. If you update the native libraries in Assets/Plugins (libsherpa-onnx-c-api.so,
sherpa-onnx-c-api.dll, onnxruntime), copy these files again from the same release tag.

SherpaOnnx.asmdef compiles them as their own assembly with unsafe code allowed
(OnlineRecognizerResult reads native strings through pointers).
