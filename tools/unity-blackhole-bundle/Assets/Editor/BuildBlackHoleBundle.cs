using System;
using System.IO;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

public static class BuildBlackHoleBundle
{
    public static void Build()
    {
        string output = Environment.GetEnvironmentVariable("PEV_BLACKHOLE_BUNDLE_OUTPUT");
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException("PEV_BLACKHOLE_BUNDLE_OUTPUT is required");

        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);

        const string shaderPath = "Assets/BlackHole.shader";
        const string computePath = "Assets/BlackHole.compute";
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
        var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(computePath);
        if (shader == null)
            throw new InvalidOperationException("Black-hole shader import failed");
        if (compute == null)
            throw new InvalidOperationException("Black-hole compute shader import failed");

        foreach (var message in ShaderUtil.GetShaderMessages(shader))
            if (message.severity == ShaderCompilerMessageSeverity.Error)
                throw new InvalidOperationException(shaderPath + ": " + message.message);
        foreach (var message in ShaderUtil.GetComputeShaderMessages(compute))
            if (message.severity == ShaderCompilerMessageSeverity.Error)
                throw new InvalidOperationException(computePath + ": " + message.message);

        var build = new AssetBundleBuild
        {
            assetBundleName = "blackhole.bundle",
            assetNames = new[] { shaderPath, computePath }
        };
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { build },
            BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        string bundlePath = Path.Combine(output, build.assetBundleName);
        if (manifest == null || !File.Exists(bundlePath))
            throw new InvalidOperationException("Black-hole bundle build failed");

        var bundle = AssetBundle.LoadFromFile(bundlePath);
        if (bundle == null)
            throw new InvalidOperationException("Built AssetBundle could not be loaded");
        try
        {
            foreach (string assetName in bundle.GetAllAssetNames())
                Debug.Log("PEV black-hole bundle asset: " + assetName);

            // These are the exact names referenced by event.json.
            var bundledShader = bundle.LoadAsset<Shader>("assets/blackhole.shader");
            var bundledCompute = bundle.LoadAsset<ComputeShader>("assets/blackhole.compute");
            if (bundledShader == null)
                throw new InvalidOperationException("AssetBundle is missing assets/blackhole.shader");
            if (bundledCompute == null)
                throw new InvalidOperationException("AssetBundle is missing assets/blackhole.compute");
            if (bundledCompute.FindKernel("BuildLensData") < 0)
                throw new InvalidOperationException("BuildLensData kernel is missing");
            if (!bundledShader.isSupported)
                throw new InvalidOperationException("Black-hole shader is unsupported on the build target");
        }
        finally
        {
            bundle.Unload(false);
        }

        Debug.Log("PEV black-hole bundle verified: " + bundlePath);
    }
}
