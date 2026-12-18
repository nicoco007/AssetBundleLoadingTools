# AssetBundleLoadingTools
A Beat Saber library that adds utilities to alleviate various problems caused by Unity upgrades.

# Features
- Automatically harmony patches `UnityEvent`s to be safe when loaded. If you're maintaining a Beat Saber mod that loads any sort of user-generated AssetBundles, it is **VERY IMPORTANT** you add this library as a dependency to avoid malicious asset bundles from executing code. In Unity 2020+, UnityEvents have [a new field that can be exploited to execute arbitrary code](https://blog.includesecurity.com/2021/06/hacking-unity-games-malicious-unity-game-objects/).
- A toggle to switch between Single Pass Instanced (SPI) and Multi-Pass XR rendering.
- Support for shaders that were made for the built-in render pipeline (BiRP). See [Legacy shaders](#legacy-shaders).
- Utilities to help load asset bundles using [C#'s task-based asynchronous pattern (`async`/`await`)](https://learn.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap).

# Legacy shaders
The game uses the Universal Render Pipeline (URP) and Single Pass Instanced (SPI) rendering. Shaders that were made for the built-in render pipeline (BiRP) usually do not work correctly with them. This library changes these shaders in memory when the game loads them. It does not change the asset bundle files.

Each part has a toggle in the "Asset Bundles" settings menu. Restart the game to apply a change.

### Basic support ("Enabled" toggle, on by default)
This part makes legacy shaders show in the two eyes with SPI. It does these things:
- It adds SPI support to compiled vertex, hull, domain, geometry, and pixel shaders that do not have it. Each eye gets its own:
  - Instance and render target slice
  - View matrix and inverse view matrix
  - Projection matrix and view-projection matrix
  - Camera position
- It gives the correct eye index to shaders that were made for the old Single Pass (double-wide) mode. Each eye uses the full screen.
- It keeps GPU instancing correct in the shaders that it changes.
- It draws passes that have the `Always`, `ForwardBase`, or `Vertex` light mode, and passes that have no light mode. Usually, URP does not draw all of these passes.
- It draws a maximum of 4 more passes that have the same light mode as an earlier pass in the shader. Usually, URP draws only the first one.
- It draws materials that have a render queue higher than 5000.

### Grab Pass (off by default)
This part supplies the screen texture that a shader requests with `GrabPass`. It does these things:
- It copies the screen immediately before the game draws an object that uses the texture. Each eye gets its own copy.
- For a `GrabPass` without a texture name, it makes a new copy for each object.
- For a `GrabPass` with a texture name, it makes a copy immediately before each camera draws the first opaque object that uses that name. It makes a new copy immediately before the camera draws the first transparent object that uses that name. All other objects that use the same name use the most recent copy, also if they have a different shader. BiRP has the same behavior.
- It ignores a `GrabPass` if the shader does not read its texture.

For a shader that reads a `GrabPass` texture, only the first 4 passes are drawn, and the first 3 `ForwardAdd` passes. Each copy uses GPU time.

### Lighting (off by default)
This part supplies Unity lights to legacy shaders. It does these things:
- It supplies the brightest directional light, the ambient color, and the light probes to `ForwardBase` passes.
- It draws `ForwardAdd` passes one time for each other directional, point, or spot light. The brightest lights at the camera position have priority.
- It obeys the culling mask of these other lights.
- It uses the light falloff of URP, not the falloff of BiRP.

The URP settings of the game control the maximum number of other lights. If they disable additional lights, `ForwardAdd` passes are not drawn. Light cookies and area lights are not supported.

### Shadows (off by default)
This part is available only when Lighting is on. It does these things:
- It lets legacy shaders cast shadows correctly into the URP shadow maps.
- It lets opaque objects receive shadows from the brightest directional light.

Transparent objects do not receive shadows. Objects do not receive shadows from other lights, or when the camera is orthographic. This library does not enable shadows in URP. A different mod must do this.

### Limits
- This feature operates only with Direct3D 11 and one specific version of Unity. If a game update changes the Unity version, this library must also be updated.
- It cannot change shaders that the game loaded before this library started.
- If it cannot change a compiled shader, it uses the initial shader and writes any error to the log.

### API
Mods can use `LegacyShaders` to find which parts a shader must have. This also operates when legacy shader support is off.
```csharp
using AssetBundleLoadingTools.Utilities;

// This returns false if the library did not see the game load the shader.
if (LegacyShaders.TryGetInfo(material.shader, out var info) && !info.IsSupported)
{
    // info.RequiredFeatures contains the parts that the shader must have.
    // info.MissingFeatures contains the required parts that are off.
}

// This gives one result for all materials on the renderers of an object.
var objectInfo = LegacyShaders.GetInfo(gameObject, out var unknownShaders);
```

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
