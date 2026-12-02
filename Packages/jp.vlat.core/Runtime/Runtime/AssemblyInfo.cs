using System.Runtime.CompilerServices;

// 外部textureの読み込み（RuntimeTextureSet）を、EditMode試験から直接検証できるようにする。
[assembly: InternalsVisibleTo("VLat.Tests.Edit")]
[assembly: InternalsVisibleTo("VLat.Editor.NDMF")]
[assembly: InternalsVisibleTo("VLat.Tests.LilToon")]
[assembly: InternalsVisibleTo("VLat.Tests.Ndmf")]
[assembly: InternalsVisibleTo("VLat.Tests.NdmfOptimizers")]
