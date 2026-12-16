#include "KakudollTransfer.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "KakudollComponent.h"
#include "KakudollLocalInput.h"
#include "KakudollMeshBake.h"
#include "KakudollProfileFactory.h"
#include "AssetToolsModule.h"
#include "Animation/MorphTarget.h"
#include "Camera/CameraComponent.h"
#include "Components/SceneCaptureComponent2D.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "MeshDescription.h"
#include "Misc/App.h"
#include "Misc/AutomationTest.h"
#include "Misc/CommandLine.h"
#include "Misc/FileHelper.h"
#include "Misc/PackageName.h"
#include "Misc/Paths.h"
#include "PreviewScene.h"
#include "Rendering/SkeletalMeshModel.h"
#include "Serialization/MemoryReader.h"
#include "Serialization/MemoryWriter.h"
#include "SkeletalRenderPublic.h"
#include "SkeletalMeshAttributes.h"
#include "SkinnedAssetCompiler.h"
#include "UObject/Package.h"
#include "UObject/SavePackage.h"
#include "UObject/StrongObjectPtr.h"

// 保存と再起動の検証は専用の一時プロジェクト内に限る。
bool KakudollLocalInput::SaveNewAsset(UObject* Asset)
{
    UPackage* Package = Asset->GetOutermost();
    if (!Package->GetName().StartsWith(TEXT("/Game/KakudollChecks/")) &&
        !Package->GetName().StartsWith(TEXT("/Game/KakudollLocal/"))) return false;
    const FString Path = FPackageName::LongPackageNameToFilename(Package->GetName(), FPackageName::GetAssetPackageExtension());
    if (FPaths::FileExists(Path)) return false;
    FSavePackageArgs Args;
    Args.TopLevelFlags = RF_Public | RF_Standalone;
    return UPackage::SavePackage(Package, Asset, *Path, Args);
}

namespace
{
const FString TestFolder = TEXT("/Game/KakudollChecks");
const FString ProfileName = TEXT("KD_Profile");
const FString MeshName = TEXT("KD_Mesh");
const FString InputName = TEXT("KD_Input");

TArray<uint8> OneShape(const TArray<FVector3f>& Points, bool bAll, uint8 Part = 0)
{
    TArray<uint8> Bytes;
    FMemoryWriter Out(Bytes, true);
    ANSICHAR Magic[] = "KDUE0001";
    if (Part != 0) Magic[7] = '2';
    Out.Serialize(Magic, 8);
    int32 Count = Points.Num();
    uint8 One = 1, Zero = 0;
    Out << Count << One << Zero << Zero << Part;
    for (double Value : {-120., 120., -90., 90., 0., 0., 0., 0., 0., 0., 0., 1.})
        Out << Value;
    for (FVector3f P : Points) Out << P.X << P.Y << P.Z;
    int32 Entries = bAll ? Count : 1;
    Out << Entries;
    for (int32 I = 0; I < Entries; ++I)
    {
        FVector3f Delta(.0f, .0f, .5f);
        Out << I << Delta.X << Delta.Y << Delta.Z;
    }
    return Bytes;
}

void Finish(USkeletalMesh* Mesh)
{
    USkinnedAsset* Assets[] = {Mesh};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
}

USkeletalMesh* DuplicateFixture(USkeletalMesh* Mesh)
{
    UObject* Outer = GetTransientPackage();
    USkeletalMesh* Copy = DuplicateObject<USkeletalMesh>(Mesh, Outer,
        MakeUniqueObjectName(Outer, USkeletalMesh::StaticClass(), TEXT("KakudollTestMesh")));
    if (Copy)
    {
        Copy->ClearFlags(RF_Public | RF_Standalone);
        Copy->SetFlags(RF_Transient);
    }
    return Copy;
}

// テスト用の複製でのみ、独立したインポート相当の LOD 1 と自動削減の LOD 2 を用意する。
bool AddFixtureLODs(USkeletalMesh* Mesh)
{
    if (!Mesh || (!Mesh->HasAnyFlags(RF_Transient) &&
        Mesh->GetOutermost()->GetName() != TestFolder / InputName)) return false;
    Finish(Mesh);
    FMeshDescription Description;
    if (Mesh->GetNumSourceModels() != 1 || !Mesh->CloneMeshDescription(0, Description)) return false;
    Mesh->PreEditChange(nullptr);
    Mesh->AddSourceModel(false);
    Mesh->GetImportedModel()->LODModels.Add(new FSkeletalMeshLODModel());
    FSkeletalMeshOptimizationSettings& Authored = Mesh->GetLODInfo(1)->ReductionSettings;
    Authored.BaseLOD = 1;
    Authored.NumOfTrianglesPercentage = 1.f;
    Authored.NumOfVertPercentage = 1.f;
    const bool bImported = Mesh->CreateMeshDescription(1, MoveTemp(Description)) && Mesh->CommitMeshDescription(1);
    Mesh->AddSourceModel(true);
    FSkeletalMeshOptimizationSettings& Generated = Mesh->GetLODInfo(2)->ReductionSettings;
    Generated.BaseLOD = 0;
    Generated.NumOfTrianglesPercentage = .5f;
    Generated.bRemapMorphTargets = false;
    Mesh->PostEditChange();
    Finish(Mesh);
    return bImported && Mesh->GetLODNum() == 3 && !Mesh->IsReductionActive(1) && Mesh->IsReductionActive(2);
}

void AddPoints(FMeshDescription& Target, const TArray<FVector3f>& Points)
{
    FSkeletalMeshAttributes Attributes(Target);
    Attributes.Register();
    auto Positions = Target.GetVertexPositions();
    for (const FVector3f P : Points)
    {
        const FVertexID Id = Target.CreateVertex();
        Positions[Id] = P;
    }
}
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollTransferTest, "Kakudoll.Editor.Transfer",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollTransferTest::RunTest(const FString& Parameters)
{
    const FVector3f A(0, 0, 0), B(2, 0, 0), C(0, 3, 0);
    const TArray<uint8> Data = OneShape({A, B, C}, false);
    FKakudollTransfer Transfer;
    TArray<uint8> Broken = Data;
    Broken.Add(0);
    TestFalse(TEXT("Trailing bytes"), Transfer.Read(Broken));
    Broken.SetNum(Data.Num() - 1);
    TestFalse(TEXT("Short delta"), Transfer.Read(Broken));
    Broken = Data;
    Broken[0] = 0;
    TestFalse(TEXT("Wrong signature"), Transfer.Read(Broken));
    Broken = Data;
    Broken[12] = 255;
    TestFalse(TEXT("Excess keys"), Transfer.Read(Broken));
    Broken = Data;
    Broken[15] = 1;
    TestFalse(TEXT("Legacy format cannot carry a part"), Transfer.Read(Broken));
    Broken[7] = '2';
    Broken[15] = 100;
    TestFalse(TEXT("Part too large"), Transfer.Read(Broken));
    Broken[15] = 0;
    TestFalse(TEXT("Numbered format needs a part"), Transfer.Read(Broken));
    Broken = Data;
    FMemory::Memset(&Broken[16], 0xff, 8);
    TestFalse(TEXT("Nonfinite support"), Transfer.Read(Broken));
    Broken = Data;
    Broken[Data.Num() - 16] = 3;
    TestFalse(TEXT("Out-of-bounds source"), Transfer.Read(Broken));
    if (!TestTrue(TEXT("Read synthetic input"), Transfer.Read(Data))) return false;

    FString Error;
    FMeshDescription Reordered;
    AddPoints(Reordered, {C, A, B, A});
    const FName Name = Transfer.Grid.MorphNames[0];
    if (!TestTrue(TEXT("Reordered and split"), Transfer.AddMorphs(Reordered, .001f, Error))) return false;
    FSkeletalMeshAttributes Attributes(Reordered);
    const auto Delta = Attributes.GetVertexMorphPositionDelta(Name);
    TestTrue(TEXT("Reordered value"), Delta[FVertexID(1)].Equals(FVector3f(0, 0, .5f)));
    TestTrue(TEXT("Second copy"), Delta[FVertexID(3)].Equals(Delta[FVertexID(1)]));
    TestTrue(TEXT("Sparse neutral"), Delta[FVertexID(0)].IsZero() && Delta[FVertexID(2)].IsZero());
    TestFalse(TEXT("Do not replace a morph"), Transfer.AddMorphs(Reordered, .001f, Error));
    FMeshDescription Combined;
    AddPoints(Combined, {C, A, B, FVector3f(0, 8, 0)});
    TestFalse(TEXT("Extra part requires opt in"), Transfer.AddMorphs(Combined, .001f, Error));
    if (!TestTrue(TEXT("Keep the extra part"), Transfer.AddMorphs(Combined, .001f, Error, true))) return false;
    const auto CombinedDelta = FSkeletalMeshAttributes(Combined).GetVertexMorphPositionDelta(Name);
    TestTrue(TEXT("Combined target"), CombinedDelta[FVertexID(1)].Equals(FVector3f(0, 0, .5f)));
    TestTrue(TEXT("Other part stays put"), CombinedDelta[FVertexID(3)].IsZero());
    FMeshDescription Wrong;
    AddPoints(Wrong, {B, C});
    TestFalse(TEXT("Unmatched source"), Transfer.AddMorphs(Wrong, .001f, Error));
    TestFalse(TEXT("All source points required even with extra parts"), Transfer.AddMorphs(Wrong, .001f, Error, true));
    TestFalse(TEXT("Nothing added on failure"), FSkeletalMeshAttributes(Wrong).HasMorphTargetPositionsAttribute(Name));
    TestTrue(TEXT("Duplicate source"), Transfer.Read(OneShape({B, B, C}, false)));
    TestFalse(TEXT("Ambiguous offsets"), Transfer.AddMorphs(Wrong, .001f, Error));
    TestFalse(TEXT("No partial changes"), FSkeletalMeshAttributes(Wrong).HasMorphTargetPositionsAttribute(Name));
    TestTrue(TEXT("Coincident source"), Transfer.Read(OneShape({B, B, C}, true)));
    TestTrue(TEXT("Equal offsets can merge"), Transfer.AddMorphs(Wrong, .001f, Error));
    const FVector3f NearA(.0008f, 0, 0);
    if (!TestTrue(TEXT("Dense source"), Transfer.Read(OneShape({A, NearA, C}, false)))) return false;
    FMeshDescription Dense;
    AddPoints(Dense, {NearA, FVector3f(.00002f, 0, 0), C});
    if (!TestTrue(TEXT("Distinct nearest matches"), Transfer.AddMorphs(Dense, .001f, Error))) return false;
    const auto DenseDelta = FSkeletalMeshAttributes(Dense).GetVertexMorphPositionDelta(Name);
    TestTrue(TEXT("Near neighbors are independent"), DenseDelta[FVertexID(0)].IsZero() &&
        DenseDelta[FVertexID(1)].Equals(FVector3f(0, 0, .5f)));
    FMeshDescription Ambiguous;
    AddPoints(Ambiguous, {NearA, FVector3f(.00035f, 0, 0), C});
    TestFalse(TEXT("Uncertain near matches rejected"), Transfer.AddMorphs(Ambiguous, .001f, Error));
    FMeshDescription Lost;
    AddPoints(Lost, {A, A, C});
    TestFalse(TEXT("Other candidate is not covered"), Transfer.AddMorphs(Lost, .001f, Error, true));

    FKakudollTransfer Oriented;
    if (!TestTrue(TEXT("Read asymmetric points"), Oriented.Read(OneShape({A, B, C, FVector3f(1, 3, 7)}, false)))) return false;
    FMeshDescription Rotated;
    AddPoints(Rotated, {FVector3f(0, 0, -3), FVector3f(-7.0002f, 1, -3), A, FVector3f(0, 2, 0), FVector3f(9, 9, 9)});
    TestFalse(TEXT("No matching transform"), Oriented.AlignMesh(Wrong, .001f, Error));
    TestFalse(TEXT("Invalid tolerance"), Oriented.AlignMesh(Rotated, 0, Error));
    Oriented.Origin = FVector(1, 2, 3);
    if (!TestTrue(TEXT("Unique mesh orientation"), Oriented.AlignMesh(Rotated, .001f, Error)) ||
        !TestTrue(TEXT("Apply to the transformed mesh"), Oriented.AddMorphs(Rotated, .001f, Error, true))) return false;
    const auto OrientedDelta = FSkeletalMeshAttributes(Rotated).GetVertexMorphPositionDelta(Name);
    TestTrue(TEXT("Delta follows position axes"), OrientedDelta[FVertexID(2)].Equals(FVector3f(-.5f, 0, 0)));
    TestTrue(TEXT("Head frame is independent"), Oriented.Origin.Equals(FVector(1, 2, 3)));
    if (!TestTrue(TEXT("Read flat points"), Oriented.Read(Data))) return false;
    TestFalse(TEXT("Do not guess a flat mesh's normal"), Oriented.AlignMesh(Combined, .001f, Error));
    TestTrue(TEXT("Ambiguity leaves input unchanged"), Oriented.Positions[1] == B &&
        Oriented.Shapes[0][0].Delta == FVector3f(0, 0, .5f));

    if (!FParse::Param(FCommandLine::Get(), TEXT("KakudollVerifyTransfer"))) return true;
    TStrongObjectPtr<UKakudollProfileFactory> Factory(NewObject<UKakudollProfileFactory>());
    for (int32 Case = 0; Case < 4; ++Case)
    {
        const FString Path = FPaths::ProjectDir() / FString::Printf(TEXT("KakudollFixture/Fixture%d"), Case);
        const FString File = Path + TEXT(".kdu");
        bool bCancelled = false;
        TestTrue(TEXT("Importer"), Factory->FactoryCanImport(File));
        TStrongObjectPtr<UKakudollProfile> Profile(Cast<UKakudollProfile>(Factory->FactoryCreateFile(
            UKakudollProfile::StaticClass(), GetTransientPackage(), NAME_None, RF_Transient,
            File, nullptr, nullptr, bCancelled)));
        if (!TestTrue(TEXT("Import .kdu"), Profile.IsValid() && !bCancelled && Transfer.Read(Profile->TransferData)))
            return false;
        const FKakudollGrid& Grid = Profile->Grid;
        TestEqual(TEXT("Keys"), Grid.MorphNames.Num(), (Case & 1) ? 6 : 3);
        TestEqual(TEXT("Part name"), Grid.MorphNames[0], FName(Case == 3 ? TEXT("KD_View_12_00") : TEXT("KD_View_00")));
        TestTrue(TEXT("Neutral"), Grid.MorphNames[1].IsNone());
        TestEqual(TEXT("Interpolation"), Grid.bLinear, Case >= 2);
        TestTrue(TEXT("View origin"), Profile->ViewOrigin.Equals(Case >= 2 ? FVector(3, 1, 2) : FVector::ZeroVector));
        double ViewYaw, ViewPitch;
        TestTrue(TEXT("Read view quaternion"), Profile->GetViewAngles(FTransform::Identity,
            Profile->ViewOrigin + FVector(100, 0, 0), ViewYaw, ViewPitch));
        TestTrue(TEXT("View orientation"), FMath::IsNearlyEqual(ViewYaw, Case >= 2 ? 30. : 0., 1.e-5));
        if (!TestEqual(TEXT("Reference count"), Transfer.Positions.Num(), 4)) return false;
        TestTrue(TEXT("Reference units and axes"), Transfer.Positions[1].Equals(FVector3f(25, 50, -50)));

        TArray<uint8> Expected;
        if (!TestTrue(TEXT("Read VLat.Core results"), FFileHelper::LoadFileToArray(Expected, *(Path + TEXT(".expected")))))
            return false;
        FMemoryReader Reader(Expected, true);
        for (int32 Sample = 0; Sample < 143; ++Sample)
        {
            double Yaw = 0., Pitch = 0., Weights[FKakudollGrid::MaxKeys];
            Reader << Yaw << Pitch;
            if (!TestTrue(TEXT("Evaluate"), Grid.Evaluate(Yaw, Pitch, Weights))) return false;
            FVector Deltas[4] = {FVector::ZeroVector, FVector::ZeroVector, FVector::ZeroVector, FVector::ZeroVector};
            for (int32 Key = 0; Key < Grid.MorphNames.Num(); ++Key)
            {
                double ExpectedWeight = 0.;
                Reader << ExpectedWeight;
                if (!TestTrue(TEXT("VLat.Core weight"), FMath::IsNearlyEqual(Weights[Key], ExpectedWeight, 1.e-8)))
                    return false;
                for (const FKakudollOffset& Item : Transfer.Shapes[Key])
                    Deltas[Item.Vertex] += FVector(Item.Delta) * Weights[Key];
            }
            for (const FVector& Value : Deltas)
            {
                FVector Reference = FVector::ZeroVector;
                Reader << Reference.X << Reference.Y << Reference.Z;
                if (!TestTrue(TEXT("VLat.Core vertex delta in cm"), Value.Equals(Reference, 1.e-5))) return false;
            }
        }
        TestTrue(TEXT("All 143 samples read"), !Reader.IsError() && Reader.Tell() == Reader.TotalSize());
    }
    return !FParse::Param(FCommandLine::Get(), TEXT("KakudollVerifyLocal")) || KakudollLocalInput::Verify(*this);
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollMaterialsTest, "Kakudoll.Editor.Materials",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollMaterialsTest::RunTest(const FString& Parameters)
{
    const FName Face(TEXT("Face")), Hair(TEXT("Hair"));
    const TArray<FVector3f> Points{{0,0,0}, {2,0,0}, {0,3,0}, {1,3,7}};
    auto Build = [&](FMeshDescription& Mesh, bool bShared)
    {
        TArray<FVector3f> Target;
        for (const FVector3f& P : Points) Target.Add(FVector3f(-P.Z, P.X, -P.Y) * 2.f + FVector3f(25, 10, -8));
        const FVector3f Coincident = Target[0];
        Target.Add(Coincident); // 同じ位置でも別パーツの頂点は動かさない
        Target.Add(FVector3f(30, 40, 50));
        Target.Add(FVector3f(20, 40, 50));
        AddPoints(Mesh, Target);
        auto Names = FSkeletalMeshAttributes(Mesh).GetPolygonGroupMaterialSlotNames();
        auto Triangle = [&](FPolygonGroupID Group, int32 A, int32 B, int32 C)
        {
            const FVertexInstanceID Corners[] = {Mesh.CreateVertexInstance(FVertexID(A)),
                Mesh.CreateVertexInstance(FVertexID(B)), Mesh.CreateVertexInstance(FVertexID(C))};
            Mesh.CreateTriangle(Group, Corners);
        };
        const FPolygonGroupID First = Mesh.CreatePolygonGroup();
        const FPolygonGroupID Second = Mesh.CreatePolygonGroup();
        Names[First] = Face;
        Names[Second] = Hair;
        Triangle(First, 0, 1, 2);
        Triangle(First, 2, 1, 3);
        Triangle(Second, bShared ? 0 : 4, 5, 6);
    };
    FKakudollTransfer Data;
    if (!TestTrue(TEXT("Material fixture"), Data.Read(OneShape(Points, false)))) return false;
    const FName Name = Data.Grid.MorphNames[0];
    FMeshDescription Combined;
    Build(Combined, false);
    FString Error;
    FKakudollVertexFilter Filter;
    TestFalse(TEXT("Empty slot"), Filter.Select(Combined, {NAME_None}, Error));
    TestFalse(TEXT("Unknown slot"), Filter.Select(Combined, {Face, FName(TEXT("Absent"))}, Error));
    TestFalse(TEXT("Duplicate slot"), Filter.Select(Combined, {Face, Face}, Error));
    TestFalse(TEXT("Other parts change overall extents"), Data.AlignMesh(Combined, .001f, Error, {}, true, true));
    if (!TestTrue(TEXT("Select only face"), Filter.Select(Combined, {Face}, Error))) return false;
    TestFalse(TEXT("Manual axes must match"), Data.AlignMesh(Combined, .001f, Error, Filter, false, true));
    if (!TestTrue(TEXT("Fit axes, uniform scale and origin"), Data.AlignMesh(Combined, .001f, Error, Filter, true, true)) ||
        !TestTrue(TEXT("Bake selected vertices"), Data.AddMorphs(Combined, .001f, Error, false, Filter))) return false;
    const auto Delta = FSkeletalMeshAttributes(Combined).GetVertexMorphPositionDelta(Name);
    TestTrue(TEXT("Delta rotates and scales without translation"), Delta[FVertexID(0)].Equals(FVector3f(-1,0,0)));
    TestTrue(TEXT("Coincident vertex is not touched"), Delta[FVertexID(4)].IsZero());
    TestTrue(TEXT("Already aligned points keep their scale despite extra geometry"),
        Data.AlignMesh(Combined, .001f, Error, {}, false, true) && Data.Shapes[0][0].Delta == FVector3f(-1,0,0));

    FMeshDescription Shared;
    Build(Shared, true);
    if (!TestTrue(TEXT("Select shared face"), Filter.Select(Shared, {Face}, Error))) return false;
    TestFalse(TEXT("Outside material shares a moving vertex"), Data.AddMorphs(Shared, .001f, Error, false, Filter));
    TestFalse(TEXT("Failed selection is not partially baked"), FSkeletalMeshAttributes(Shared).HasMorphTargetPositionsAttribute(Name));
    if (!TestTrue(TEXT("Include both slots"), Filter.Select(Shared, {Hair, Face}, Error))) return false;
    TestTrue(TEXT("Shared motion with both materials selected"), Data.AddMorphs(Shared, .001f, Error, true, Filter));
    return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollLODTest, "Kakudoll.Editor.LevelsOfDetail",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollLODTest::RunTest(const FString& Parameters)
{
    TStrongObjectPtr<USkeletalMesh> Cube(LoadObject<USkeletalMesh>(nullptr,
        TEXT("/Engine/EngineMeshes/SkeletalCube.SkeletalCube")));
    if (!TestTrue(TEXT("Engine skeletal mesh"), Cube.IsValid())) return false;
    Finish(Cube.Get());
    FMeshDescription Description;
    if (!TestTrue(TEXT("Read original LOD0"), Cube->CloneMeshDescription(0, Description))) return false;
    TArray<FVector3f> Points;
    const auto Positions = Description.GetVertexPositions();
    for (FVertexID Id : Description.Vertices().GetElementIDs())
        Points.Add(Positions[Id] * .5f + FVector3f(12, 20, 30));
    TStrongObjectPtr<UKakudollProfile> Profile(NewObject<UKakudollProfile>());
    Profile->bFitMeshScaleAndOffset = true;
    Profile->TransferData = OneShape(Points, true);
    FKakudollTransfer Transfer;
    if (!TestTrue(TEXT("Create LOD profile"), Transfer.Read(Profile->TransferData))) return false;
    Profile->Grid = Transfer.Grid;
    const FName Name = Transfer.Grid.MorphNames[0];

    TStrongObjectPtr<USkeletalMesh> Source(DuplicateFixture(Cube.Get()));
    if (!TestTrue(TEXT("Prepare authored and generated LODs"), AddFixtureLODs(Source.Get()))) return false;

    TArray<FMeshDescription> Scratch;
    FString Error;
    if (!KakudollMeshBake::Prepare(Source.Get(), Profile.Get(), Scratch, Error))
    {
        AddError(Error);
        return false;
    }
    TestTrue(TEXT("Authored LOD cloned"), Scratch[1].Vertices().Num() > 0);
    TestTrue(TEXT("Generated LOD kept procedural"), Scratch[2].Vertices().Num() == 0);
    TStrongObjectPtr<USkeletalMesh> Copy(DuplicateFixture(Source.Get()));
    if (!KakudollMeshBake::CommitToCopy(Copy.Get(), MoveTemp(Scratch), Profile.Get(), Error))
    {
        AddError(Error);
        return false;
    }
    TestNull(TEXT("No source morph"), Source->FindMorphTarget(Name));
    TestFalse(TEXT("Original settings preserved"), Source->GetLODInfo(2)->ReductionSettings.bRemapMorphTargets);
    TestTrue(TEXT("Copy uses remapping"), Copy->GetLODInfo(2)->ReductionSettings.bRemapMorphTargets);
    TestTrue(TEXT("Original bounds preserved"), Source->GetBounds().GetBox().Equals(Cube->GetBounds().GetBox(), .001));
    const FBox Bounds = Copy->GetBounds().GetBox().ExpandBy(.001);
    const UMorphTarget* Target = Copy->FindMorphTarget(Name);
    for (int32 LOD = 0; LOD < 3; ++LOD)
    {
        if (!TestTrue(TEXT("Built each LOD"), Target && Target->HasDataForLOD(LOD))) return false;
        const auto Deltas = Target->GetMorphTargetDeltas(LOD);
        TestEqual(TEXT("All LOD vertices have deltas"), Deltas.Num(), static_cast<int32>(Copy->GetImportedModel()->LODModels[LOD].NumVertices));
        TSet<uint32> Indices;
        TArray<FSoftSkinVertex> Vertices;
        Copy->GetImportedModel()->LODModels[LOD].GetVertices(Vertices);
        for (const auto& Delta : Deltas)
        {
            Indices.Add(Delta.SourceIdx);
            if (!TestTrue(TEXT("Valid destination vertex"), Delta.SourceIdx < static_cast<uint32>(Vertices.Num()))) return false;
            const FVector P(Vertices[Delta.SourceIdx].Position);
            TestTrue(TEXT("Neutral and adjusted vertex in bounds"), Bounds.IsInside(P) && Bounds.IsInside(P + FVector(Delta.PositionDelta)));
            TestTrue(TEXT("Same fitted scale on all LODs"), Delta.PositionDelta.Equals(FVector3f(0, 0, 1.f), .0001f));
        }
        TestEqual(TEXT("All vertex indices are unique"), Indices.Num(), Deltas.Num());
        AddInfo(FString::Printf(TEXT("LOD %d has %d deltas, tolerance %.4f"), LOD, Deltas.Num(),
            Copy->GetLODInfo(LOD)->MorphTargetPositionErrorTolerance));
    }
    return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollPartsTest, "Kakudoll.Editor.Parts",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollPartsTest::RunTest(const FString& Parameters)
{
    TStrongObjectPtr<USkeletalMesh> Cube(LoadObject<USkeletalMesh>(nullptr,
        TEXT("/Engine/EngineMeshes/SkeletalCube.SkeletalCube")));
    if (!TestTrue(TEXT("Engine fixture"), Cube.IsValid())) return false;
    Finish(Cube.Get());
    FMeshDescription Original;
    if (!TestTrue(TEXT("Original LOD"), Cube->CloneMeshDescription(0, Original))) return false;
    TArray<FVector3f> Points[2];
    const auto Positions = Original.GetVertexPositions();
    for (const auto Id : Original.Vertices().GetElementIDs())
        Points[Positions[Id].X == Positions[FVertexID(0)].X ? 0 : 1].Add(Positions[Id]);
    if (!TestTrue(TEXT("Two regions"), !Points[0].IsEmpty() && !Points[1].IsEmpty())) return false;

    TStrongObjectPtr<USkeletalMesh> Copies[2];
    TStrongObjectPtr<UKakudollProfile> Profiles[2];
    TStrongObjectPtr<UKakudollComponent> Drivers[2];
    FName Names[2];
    for (int32 I = 0; I < 2; ++I)
    {
        USkeletalMesh* Source = I == 0 ? Cube.Get() : Copies[0].Get();
        Profiles[I].Reset(NewObject<UKakudollProfile>());
        Profiles[I]->TransferData = OneShape(Points[I], true, I + 1);
        FKakudollTransfer Parsed;
        if (!TestTrue(TEXT("Numbered profile"), Parsed.Read(Profiles[I]->TransferData))) return false;
        Profiles[I]->Grid = Parsed.Grid;
        Profiles[I]->bAllowExtraVertices = true;
        Names[I] = Parsed.Grid.MorphNames[0];
        TArray<FMeshDescription> Scratch;
        FString Error;
        Copies[I].Reset(DuplicateFixture(Source));
        if (!KakudollMeshBake::Prepare(Source, Profiles[I].Get(), Scratch, Error) ||
            !KakudollMeshBake::CommitToCopy(Copies[I].Get(), MoveTemp(Scratch), Profiles[I].Get(), Error))
        {
            AddError(Error);
            return false;
        }
        TestNull(TEXT("Previous asset unchanged"), Source->FindMorphTarget(Names[I]));
        TestFalse(TEXT("Duplicate part blocked"), KakudollMeshBake::Prepare(Copies[I].Get(), Profiles[I].Get(), Scratch, Error));
    }
    TSet<uint32> Covered;
    TStrongObjectPtr<USkeletalMeshComponent> Mesh(NewObject<USkeletalMeshComponent>());
    Mesh->SetSkeletalMesh(Copies[1].Get());
    for (int32 I = 0; I < 2; ++I)
    {
        const auto* Target = Copies[1]->FindMorphTarget(Names[I]);
        if (!TestTrue(TEXT("Both parts preserved"), Target && Target->HasDataForLOD(0))) return false;
        for (const auto& Item : Target->GetMorphTargetDeltas(0))
        {
            TestFalse(TEXT("Disjoint regions"), Covered.Contains(Item.SourceIdx));
            Covered.Add(Item.SourceIdx);
        }
        Drivers[I].Reset(NewObject<UKakudollComponent>());
        Drivers[I]->Profile = Profiles[I].Get();
        Drivers[I]->TargetMesh = Mesh.Get();
        TestTrue(TEXT("Drive part"), Drivers[I]->ApplyAngles(I * 60., 0.));
    }
    TestEqual(TEXT("Both regions cover the mesh"), Covered.Num(),
        static_cast<int32>(Copies[1]->GetImportedModel()->LODModels[0].NumVertices));
    TestEqual(TEXT("First weight"), Mesh->GetMorphTarget(Names[0]), 1.f);
    TestEqual(TEXT("Second weight"), Mesh->GetMorphTarget(Names[1]), .5f);
    Drivers[0]->ReleaseMorphs();
    TestEqual(TEXT("Second weight survives release"), Mesh->GetMorphTarget(Names[1]), .5f);
    TStrongObjectPtr<USkeletalMesh> Layered(DuplicateFixture(Copies[1].Get()));
    TStrongObjectPtr<UKakudollProfile> Third(NewObject<UKakudollProfile>());
    Third->TransferData = OneShape(Points[0], true, 3);
    Third->bAllowExtraVertices = true;
    FKakudollTransfer Parsed;
    if (!TestTrue(TEXT("Overlapping part"), Parsed.Read(Third->TransferData))) return false;
    Third->Grid = Parsed.Grid;
    TArray<FMeshDescription> Scratch;
    FString Error;
    if (!KakudollMeshBake::Prepare(Copies[1].Get(), Third.Get(), Scratch, Error) ||
        !KakudollMeshBake::CommitToCopy(Layered.Get(), MoveTemp(Scratch), Third.Get(), Error))
    {
        AddError(Error);
        return false;
    }
    TestTrue(TEXT("Overlapping corrections have space to add up"),
        Layered->GetBounds().GetBox().Max.Z >= Copies[1]->GetBounds().GetBox().Max.Z + .499);
    return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FKakudollMeshTest, "Kakudoll.Editor.Mesh",
    EAutomationTestFlags::EditorContext | EAutomationTestFlags::EngineFilter)

bool FKakudollMeshTest::RunTest(const FString& Parameters)
{
    TStrongObjectPtr<USkeletalMesh> Source(LoadObject<USkeletalMesh>(nullptr,
        TEXT("/Engine/EngineMeshes/SkeletalCube.SkeletalCube")));
    if (!TestTrue(TEXT("Engine skeletal mesh"), Source.IsValid())) return false;
    USkinnedAsset* Assets[] = {Source.Get()};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
    FMeshDescription Description;
    if (!TestTrue(TEXT("Read LOD0"), Source->CloneMeshDescription(0, Description))) return false;
    TArray<FVector3f> Points;
    const auto Positions = Description.GetVertexPositions();
    for (FVertexID Id : Description.Vertices().GetElementIDs()) Points.Add(Positions[Id]);
    const bool bWrite = FParse::Param(FCommandLine::Get(), TEXT("KakudollSaveCheck"));
    const bool bRead = FParse::Param(FCommandLine::Get(), TEXT("KakudollReloadCheck"));
    const FString ProfilePath = TestFolder / ProfileName;
    const FString MeshPath = TestFolder / MeshName;
    if ((bWrite || bRead) && (FCString::Strcmp(FApp::GetProjectName(), TEXT("KakudollCheck")) != 0 ||
        !FPaths::FileExists(FPaths::ProjectDir() / TEXT("KakudollFixture/Fixture0.kdu")) || (bWrite && bRead)))
    {
        AddError(TEXT("Use test_ue5.py with a disposable host for persistence tests."));
        return false;
    }
    if (bWrite && (FPackageName::DoesPackageExist(ProfilePath) || FPackageName::DoesPackageExist(MeshPath) ||
        FPackageName::DoesPackageExist(TestFolder / InputName)))
    {
        AddError(TEXT("Refusing to replace an existing test asset."));
        return false;
    }
    if (bWrite || bRead)
    {
        // 保存試験ではエディターの通常のアセット複製で入力を作る。一時の入力自体は保存しない。
        Source.Reset(bWrite ? Cast<USkeletalMesh>(FAssetToolsModule::GetModule().Get().DuplicateAsset(
            InputName, TestFolder, Source.Get())) : DuplicateFixture(Source.Get()));
        if (!TestTrue(TEXT("Create three LOD fixture"), AddFixtureLODs(Source.Get()))) return false;
    }
    const TArray<uint8> Input = OneShape(Points, true);
    TStrongObjectPtr<UKakudollProfile> Profile;
    if (bRead)
    {
        Profile.Reset(LoadObject<UKakudollProfile>(nullptr, *(ProfilePath + TEXT(".") + ProfileName)));
        if (!TestTrue(TEXT("Reload editor-only input"), Profile.IsValid() && Profile->TransferData == Input)) return false;
    }
    else if (bWrite)
    {
        const FString Filename = FPaths::ProjectDir() / TEXT("KakudollFixture/Mesh.kdu");
        if (!TestTrue(TEXT("Write local input"), !FPaths::FileExists(Filename) &&
            FFileHelper::SaveArrayToFile(Input, *Filename))) return false;
        TStrongObjectPtr<UKakudollProfileFactory> Factory(NewObject<UKakudollProfileFactory>());
        bool bCancelled = false;
        Profile.Reset(Cast<UKakudollProfile>(Factory->FactoryCreateFile(UKakudollProfile::StaticClass(),
            CreatePackage(*ProfilePath), FName(*ProfileName), RF_Public | RF_Standalone | RF_Transactional,
            Filename, nullptr, nullptr, bCancelled)));
        if (!TestTrue(TEXT("Import mesh profile"), Profile.IsValid() && !bCancelled)) return false;
    }
    else
    {
        Profile.Reset(NewObject<UKakudollProfile>());
        Profile->TransferData = Input;
    }
    FKakudollTransfer Transfer;
    if (!TestTrue(TEXT("Make local profile"), Transfer.Read(Profile->TransferData))) return false;
    if (!bWrite && !bRead) Profile->Grid = Transfer.Grid;
    if (!TestTrue(TEXT("Profile grid"), Profile->Grid.IsValid() && Profile->Grid.MorphNames == Transfer.Grid.MorphNames))
        return false;
    const FName Name = Profile->Grid.MorphNames[0];
    TArray<FMeshDescription> Scratch;
    FString Error;
    const double SavedStart = Profile->Grid.YawStart;
    Profile->Grid.YawStart = Profile->Grid.YawEnd;
    TestFalse(TEXT("Invalid edited grid"), KakudollMeshBake::Prepare(Source.Get(), Profile.Get(), Scratch, Error));
    Profile->Grid.YawStart = SavedStart;
    if (!KakudollMeshBake::Prepare(Source.Get(), Profile.Get(), Scratch, Error))
    {
        AddError(Error);
        return false;
    }
    TStrongObjectPtr<USkeletalMesh> Copy;
    if (bRead)
    {
        Copy.Reset(LoadObject<USkeletalMesh>(nullptr, *(MeshPath + TEXT(".") + MeshName)));
    }
    else if (bWrite)
    {
        Copy.Reset(Cast<USkeletalMesh>(FAssetToolsModule::GetModule().Get().DuplicateAsset(MeshName, TestFolder, Source.Get())));
    }
    else
    {
        Copy.Reset(DuplicateFixture(Source.Get()));
    }
    if (!TestTrue(TEXT("Separate copy"), Copy.IsValid() && Copy.Get() != Source.Get())) return false;
    if (bWrite && !TestEqual(TEXT("Fixture copy path"), Copy->GetOutermost()->GetName(), MeshPath)) return false;
    if (!bRead && !KakudollMeshBake::CommitToCopy(Copy.Get(), MoveTemp(Scratch), Profile.Get(), Error))
    {
        AddError(Error);
        return false;
    }
    USkinnedAsset* Duplicates[] = {Copy.Get()};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Duplicates);
    if (bWrite && !TestTrue(TEXT("Save both packages"), KakudollLocalInput::SaveNewAsset(Profile.Get()) &&
        KakudollLocalInput::SaveNewAsset(Copy.Get())))
        return false;
    TestNull(TEXT("Original intact"), Source->FindMorphTarget(Name));
    const UMorphTarget* Target = Copy->FindMorphTarget(Name);
    if (!TestTrue(TEXT("LOD0 built"), Target && Target->HasDataForLOD(0))) return false;
    if ((bWrite || bRead) && !TestTrue(TEXT("All three saved LODs"), Copy->GetLODNum() == 3 &&
        Target->HasDataForLOD(1) && Target->HasDataForLOD(2))) return false;
    const auto Deltas = Target->GetMorphTargetDeltas(0);
    TestTrue(TEXT("Built deltas present"), Deltas.Num() >= Points.Num());
    for (const auto& Item : Deltas)
        TestTrue(TEXT("Built delta in cm"), Item.PositionDelta.Equals(FVector3f(0, 0, .5f)));
    TArray<FMeshDescription> Again;
    TestFalse(TEXT("No collision"), KakudollMeshBake::Prepare(Copy.Get(), Profile.Get(), Again, Error));

    TStrongObjectPtr<USkeletalMeshComponent> Mesh(NewObject<USkeletalMeshComponent>());
    Mesh->SetSkeletalMesh(Copy.Get());
    Mesh->SetForcedLOD(1);
    TStrongObjectPtr<UKakudollComponent> Driver(NewObject<UKakudollComponent>());
    Driver->Profile = Profile.Get();
    TestFalse(TEXT("No GPU morph settings without a target"), Driver->IsGpuMorphRenderingConfigured());
    TestFalse(TEXT("No skin cache override without a target"), Driver->TryEnableSkinCacheForTarget());
    Driver->TargetMesh = Mesh.Get();
    const auto InitialUsage = Mesh->SkinCacheUsage;
    TestFalse(TEXT("No override on an unregistered mesh"), Driver->TryEnableSkinCacheForTarget());
    TestTrue(TEXT("Preserve unregistered mesh settings"), Mesh->SkinCacheUsage == InitialUsage);
    const FName Expression(TEXT("UnrelatedExpression"));
    Mesh->SetMorphTarget(Expression, .4f);
    Mesh->SetMorphTarget(Name, .2f);
    TestTrue(TEXT("Drive"), Driver->ApplyAngles(0, 0));
    TestEqual(TEXT("Full weight"), Mesh->GetMorphTarget(Name), 1.f);
    TestTrue(TEXT("Blend"), Driver->ApplyAngles(60, 0));
    TestEqual(TEXT("Half weight"), Mesh->GetMorphTarget(Name), .5f);
    TestTrue(TEXT("Off support"), Driver->ApplyAngles(160, 0));
    TestEqual(TEXT("Prior value restored"), Mesh->GetMorphTarget(Name), .2f);
    Driver->ApplyAngles(0, 0);
    Mesh->SetMorphTarget(Name, .7f);
    Driver->ReleaseMorphs();
    TestEqual(TEXT("External update preserved"), Mesh->GetMorphTarget(Name), .7f);
    Mesh->SetMorphTarget(Name, .0f);
    Driver->ApplyAngles(0, 0);
    Driver->Deactivate();
    TestFalse(TEXT("Remove override"), Mesh->GetMorphTargetCurves().Contains(Name));
    Driver->ApplyAngles(0, 0);
    Driver->HeadSocket = TEXT("MissingSocket");
    TestFalse(TEXT("Missing socket"), Driver->ApplyCameraPosition(FVector(100, 0, 0)));
    TestFalse(TEXT("Release on error"), Mesh->GetMorphTargetCurves().Contains(Name));
    Profile->Grid.MorphNames[0] = TEXT("MissingMorph");
    TestFalse(TEXT("Unknown morph"), Driver->ApplyAngles(0, 0));
    TestEqual(TEXT("Other curve intact"), Mesh->GetMorphTarget(Expression), .4f);

    // プレビュー用ワールドのボーン、カメラ、実際に評価されたモーフの重みも比較する。
    FPreviewScene Scene(FPreviewScene::ConstructionValues().SetCreateDefaultLighting(false)
        .AllowAudioPlayback(false).ShouldSimulatePhysics(false).SetTransactional(false));
    TStrongObjectPtr<UCameraComponent> Camera(NewObject<UCameraComponent>());
    Scene.AddComponent(Mesh.Get(), FTransform(FRotator(27, 46, 13), FVector(10, 100, 50)));
    Scene.AddComponent(Camera.Get(), FTransform::Identity);
    Scene.AddComponent(Driver.Get(), FTransform::Identity);
    Profile->Grid.MorphNames[0] = Name;
    Driver->HeadSocket = Mesh->GetBoneName(0);
    Driver->ViewCamera = Camera.Get();
    Mesh->RefreshBoneTransforms();
    const FTransform Head = Mesh->GetSocketTransform(Driver->HeadSocket, RTS_World);
    const int32 Index = Copy->GetMorphTargets().IndexOfByKey(Target);
    const bool bSkin = FParse::Param(FCommandLine::Get(), TEXT("KakudollVerifySkin"));
    TArray<TArray<FFinalSkinVertex>> Neutral;
    if (bSkin)
    {
        if (!TestNotNull(TEXT("Mesh render state"), Mesh->GetMeshObject())) return false;
        Neutral.SetNum(Copy->GetLODNum());
        for (int32 LOD = 0; LOD < Neutral.Num(); ++LOD)
        {
            Mesh->GetCPUSkinnedVertices(Neutral[LOD], LOD);
            if (!TestTrue(TEXT("Neutral skinned positions"), !Neutral[LOD].IsEmpty())) return false;
            FBox3f Box(ForceInit);
            for (const auto& Vertex : Neutral[LOD]) Box += Vertex.Position;
            const FBox Bounds = Copy->GetBounds().GetBox().ExpandBy(.001);
            TestTrue(TEXT("Saved bounds cover each LOD"), Bounds.IsInside(FVector(Box.Min)) &&
                Bounds.IsInside(FVector(Box.Max) + FVector(0, 0, .5)));
        }
    }
    auto CheckCamera = [&](FVector Local, float Weight)
    {
        Camera->SetWorldLocation(Head.TransformPosition(Local));
        Driver->TickComponent(1.f / 60, LEVELTICK_All, &Driver->PrimaryComponentTick);
        TestTrue(TEXT("Camera override"), FMath::IsNearlyEqual(Mesh->GetMorphTarget(Name), Weight));
        TestTrue(TEXT("Visible in current frame before next bone refresh"), Mesh->MorphTargetWeights.IsValidIndex(Index) &&
            FMath::IsNearlyEqual(Mesh->MorphTargetWeights[Index], Weight));
        for (int32 LOD = 0; LOD < Neutral.Num(); ++LOD)
        {
            TArray<FFinalSkinVertex> Result;
            Mesh->GetCPUSkinnedVertices(Result, LOD);
            if (!TestEqual(TEXT("Rendered vertex count"), Result.Num(), Neutral[LOD].Num())) return;
            for (int32 I = 0; I < Result.Num(); ++I)
            {
                const FVector3f Delta = Result[I].Position - Neutral[LOD][I].Position;
                if (!Delta.Equals(FVector3f(0, 0, Weight * .5f), .0001f))
                    AddError(FString::Printf(TEXT("Skinned displacement LOD %d vertex %d weight %.3f delta %s"),
                        LOD, I, Weight, *Delta.ToString()));
            }
        }
        Mesh->RefreshBoneTransforms();
        TestTrue(TEXT("Evaluated mesh weight"), Mesh->MorphTargetWeights.IsValidIndex(Index) &&
            FMath::IsNearlyEqual(Mesh->MorphTargetWeights[Index], Weight));
    };
    CheckCamera(FVector(100, 0, 0), 1.f);
    CheckCamera(FVector(50, 50 * FMath::Sqrt(3.), 0), .5f);
    CheckCamera(FVector(-100, 0, 0), 0.f);
    CheckCamera(FVector(100, 0, 0), 1.f);

    // 別カメラ用のメッシュが本体のボーンを共有しても、視点の補正を混ぜない。
    TStrongObjectPtr<USkeletalMeshComponent> Follower(NewObject<USkeletalMeshComponent>());
    Follower->SetSkeletalMesh(Copy.Get());
    Scene.AddComponent(Follower.Get(), Mesh->GetComponentTransform());
    Follower->SetLeaderPoseComponent(Mesh.Get());
    TStrongObjectPtr<UKakudollComponent> Secondary(NewObject<UKakudollComponent>());
    Secondary->TargetMesh = Follower.Get();
    Secondary->Profile = Profile.Get();
    Secondary->bIndependentFollowerView = true;
    Secondary->HeadSocket = Driver->HeadSocket;
    Secondary->ViewCapture = NewObject<USceneCaptureComponent2D>();
    Secondary->ViewCapture->bCaptureEveryFrame = false;
    Secondary->ViewCapture->bCaptureOnMovement = false;
    Scene.AddComponent(Secondary->ViewCapture.Get(), FTransform::Identity);
    Scene.AddComponent(Secondary.Get(), FTransform::Identity);
    auto CheckFollower = [&](float Weight)
    {
        TestTrue(TEXT("Independent capture weight"), Follower->MorphTargetWeights.IsValidIndex(Index) &&
            FMath::IsNearlyEqual(Follower->MorphTargetWeights[Index], Weight));
        TestEqual(TEXT("Main view unchanged"), Mesh->GetMorphTarget(Name), 1.f);
    };
    Follower->UpdateFollowerComponent();
    CheckFollower(1.f);
    for (double Angle : {160., 60., 160.})
    {
        const float Weight = Angle == 60. ? .5f : 0.f;
        Secondary->ViewCapture->SetWorldLocation(Head.TransformPosition(FRotator(0, Angle, 0).Vector() * 100.));
        Secondary->TickComponent(1.f / 60, LEVELTICK_All, &Secondary->PrimaryComponentTick);
        CheckFollower(Weight);
        Follower->UpdateFollowerComponent();
        CheckFollower(Weight);
    }
    Secondary->ReleaseMorphs();
    TestFalse(TEXT("Follower released"), Follower->GetMorphTargetCurves().Contains(Name));
    CheckFollower(1.f);
    Follower->UpdateFollowerComponent();
    CheckFollower(1.f);
    Follower->SetMorphTarget(Name, .25f);
    Secondary->ApplyAngles(160., 0.);
    CheckFollower(0.f);
    Secondary->ReleaseMorphs();
    CheckFollower(.25f);
    TestEqual(TEXT("Prior follower curve restored"), Follower->GetMorphTarget(Name), .25f);
    Scene.RemoveComponent(Secondary.Get());
    Scene.RemoveComponent(Secondary->ViewCapture.Get());
    Follower->SetLeaderPoseComponent(nullptr);
    Scene.RemoveComponent(Follower.Get());

    Scene.RemoveComponent(Driver.Get());
    TestFalse(TEXT("Unregister releases override"), Mesh->GetMorphTargetCurves().Contains(Name));
    TestTrue(TEXT("Unregister removes the visible weight"), Mesh->MorphTargetWeights.IsValidIndex(Index) &&
        FMath::IsNearlyZero(Mesh->MorphTargetWeights[Index]));
    Scene.RemoveComponent(Camera.Get());
    Scene.RemoveComponent(Mesh.Get());
    return true;
}
#endif
