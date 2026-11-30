# Recompile the Vulkan shaders (src/RefractorForge.VkTrace/Shaders/*.comp -> *.spv): the traced view (trace) and
# the traced bake's light gathering (gather). Needs the Vulkan SDK's glslangValidator; the .spv files are checked
# in, so an ordinary build does not.
param([string]$Sdk = $env:VULKAN_SDK)
if (-not $Sdk) { $Sdk = 'C:\VulkanSDK\1.3.296.0' }
$dir = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\RefractorForge.VkTrace\Shaders'
foreach ($name in 'trace', 'gather') {
    & (Join-Path $Sdk 'Bin\glslangValidator.exe') -V --target-env vulkan1.2 (Join-Path $dir "$name.comp") -o (Join-Path $dir "$name.spv")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & (Join-Path $Sdk 'Bin\spirv-val.exe') --target-env vulkan1.2 (Join-Path $dir "$name.spv")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
exit 0
