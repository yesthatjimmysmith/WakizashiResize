using System.Runtime.InteropServices;

public static unsafe class LlamaNative
{
    const string Lib = "llama";

    [DllImport(Lib)]
    public static extern nint llama_model_load(string path, in LlamaModelParams p);

    [DllImport(Lib)]
    public static extern nint llama_new_context_with_model(nint model, in LlamaContextParams p);

    [DllImport(Lib)]
    public static extern int llama_eval(nint ctx, int* tokens, int n, int n_past);

    [DllImport(Lib)]
    public static extern void llama_free(nint ctx);

    [DllImport(Lib)]
    public static extern void llama_free_model(nint model);
}

// Minimal placeholder types so the P/Invoke signatures compile. The real
// llama parameters are not required by the application when the native
// library isn't used; keep these as empty structs to satisfy the compiler.
public readonly struct LlamaModelParams { }
public readonly struct LlamaContextParams { }
