# AssetBundleLoadingTools
A Beat Saber library that adds utilities to alleviate various problems caused by Unity upgrades.

# Features
- Automatically harmony patches `UnityEvent`s to be safe when loaded. If you're maintaining a Beat Saber mod that loads any sort of user-generated AssetBundles, it is **VERY IMPORTANT** you add this library as a dependency to avoid malicious asset bundles from executing code. In Unity 2020+, UnityEvents have [a new field that can be exploited to execute arbitrary code](https://blog.includesecurity.com/2021/06/hacking-unity-games-malicious-unity-game-objects/).
- A toggle to switch between Single Pass Instanced (SPI) and Multi-Pass XR rendering.
- Patches compiled shaders made for the built-in render pipeline as they're loaded so they render in both eyes with SPI, without changing the asset bundles. This depends on the exact version of Unity, so it stops working when the game updates Unity until this library is updated too.
  - Optionally lights them with Unity's built-in lights (off by default).
  - Optionally lets them cast shadows and receive shadows from the main light (off by default). Another mod has to turn on shadows in the game's URP settings.
- Utilities to help load asset bundles using [C#'s task-based asynchronous pattern (`async`/`await`)](https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap).

# Usage
> [!IMPORTANT]
> The public `ShaderRepair` API is retained for downstream compatibility after the transition from BiRP to URP. The current implementation does not replace shaders; until a URP-compatible solution is implemented, `AllShadersReplaced` is `false` and `MissingShaderNames` contains the names of the shaders encountered.

### Example Usage
```csharp
using AssetBundleLoadingTools.Utilities;

var assetBundle = await AssetBundleExtensions.LoadFromFileAsync(bundlePath);
var gameObject = await AssetBundleExtensions.LoadAssetAsync<GameObject>(assetName);
var replacementInfo = await ShaderRepair.FixShadersOnGameObjectAsync(gameObject);

// Handle replacement information
if (!replacementInfo.AllShadersReplaced)
{
    // No URP-compatible shader replacement is implemented yet.
    // MissingShaderNames contains the shader names that could not be replaced.
}
```

### Advanced Usage
```csharp
using AssetBundleLoadingTools.Utilities;
using AssetBundleLoadingTools.Models.Shaders;

// Some models have custom types that aren't renderers and contain a material
// For example, custom sabers have CustomTrails with a TrailRenderer property
// These can't be automatically found with FixShadersOnGameObject, and it's
// your responsibility to manually provide them.

// IMPORTANT: Always call only *one* ShaderRepair method for each GameObject.
// If you call FixShadersOnGameObject on a saber then FixShaderOnMaterial on
// the saber's trails, the second call is missing important material context
// from the first call.

var assetBundle = await AssetBundleExtensions.LoadFromFileAsync(bundlePath);
var gameObject = await AssetBundleExtensions.LoadAssetAsync<GameObject>(assetName);

List<Material> materials = ShaderRepair.GetMaterialsFromGameObjectRenderers(gameObject);

// Manually add CustomTrails to materials list
foreach (var customTrail in gameObject.GetComponentsInChildren<CustomTrail>(true))
{
    if (!materials.Contains(customTrail.TrailMaterial))
    {
        materials.Add(customTrail.TrailMaterial);
    }
}

var replacementInfo = await ShaderRepair.FixShadersOnMaterialsAsync(materials);
```

### Synchronous Usage
```csharp
using AssetBundleLoadingTools.Utilities;

// NOTE: Although the library contains synchronous methods for everything, it's
// discouraged. Please use async for model loading & shader replacement
// whenever possible. Large models may involve loading a lot of shaders and can
// cause noticeable lag spikes.

var assetBundle = AssetBundle.LoadFromFile(bundlePath);
var gameObject = assetBundle.LoadAsset<GameObject>(assetName);
var replacementInfo = ShaderRepair.FixShadersOnGameObject(gameObject);
```
### AssetBundleExtensions
```csharp
using AssetBundleLoadingTools.Utilities;

// AssetBundleLoadingTools contains some extensions to make awaiting
// AssetBundles and assets easier.
await AssetBundleExtensions.LoadFromFileAsync(path); 
await AssetBundleExtensions.LoadFromMemoryAsync(bytes); 
await AssetBundleExtensions.LoadFromStreamAsync(stream); 

// Generic method for loading assets similar to AssetBundle.LoadAssetAsync<T>
await AssetBundleExtensions.LoadAssetAsync<GameObject>(assetBundle, assetName);
await AssetBundleExtensions.LoadAssetAsync<Material>(assetBundle, materialAssetName);
```

### ShaderRepair
```csharp
using AssetBundleLoadingTools.Utilities;

// ShaderRepair contains multiple ways to fix shaders in legacy AssetBundles.
// IMPORTANT: Always call only *one* ShaderRepair method for each GameObject.
// If you call FixShadersOnGameObject on a saber then FixShaderOnMaterial on
// the saber's trails, the second call is missing important material context
// from the first call.

// Async
await ShaderRepair.FixShadersOnGameObjectAsync(gameObject);
await ShaderRepair.FixShadersOnMaterialsAsync(materials);
await ShaderRepair.FixShaderOnMaterialAsync(material);

// Sync
ShaderRepair.FixShadersOnGameObject(gameObject);
ShaderRepair.FixShadersOnMaterials(materials);
ShaderRepair.FixShaderOnMaterial(material);
```

# TODO:
- Reformat project so only the absolute necessities (some public APIs in Utilities) are static (maybe use DI too).
- Implement URP-compatible shader fixing and/or replacement.
