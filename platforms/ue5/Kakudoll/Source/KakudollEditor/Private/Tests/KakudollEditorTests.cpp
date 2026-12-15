#include "KakudollTransfer.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "KakudollComponent.h"
#include "KakudollMeshBake.h"
#include "KakudollProfileFactory.h"
#include "AssetToolsModule.h"
#include "Animation/MorphTarget.h"
#include "Camera/CameraComponent.h"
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
#include "Serialization/MemoryReader.h"
#include "Serialization/MemoryWriter.h"
#include "SkeletalRenderPublic.h"
#include "SkeletalMeshAttributes.h"
#include "SkinnedAssetCompiler.h"
#include "UObject/Package.h"
#include "UObject/SavePackage.h"
#include "UObject/StrongObjectPtr.h"

namespace
{
// 保存と再起動の検証は専用の一時プロジェクト内に限る。
const FString TestFolder = TEXT("/Game/KakudollChecks");
const FString ProfileName = TEXT("KD_Profile");
const FString MeshName = TEXT("KD_Mesh");

bool SaveNewAsset(UObject* Asset)
{
    UPackage* Package = Asset->GetOutermost();
    const FString Path = FPackageName::LongPackageNameToFilename(Package->GetName(), FPackageName::GetAssetPackageExtension());
    if (FPaths::FileExists(Path)) return false;
    FSavePackageArgs Args;
    Args.TopLevelFlags = RF_Public | RF_Standalone;
    return UPackage::SavePackage(Package, Asset, *Path, Args);
}

TArray<uint8> OneShape(const TArray<FVector3f>& Points, bool bAll)
{
    TArray<uint8> Bytes;
    FMemoryWriter Out(Bytes, true);
    ANSICHAR Magic[] = "KDUE0001";
    Out.Serialize(Magic, 8);
    int32 Count = Points.Num();
    uint8 One = 1, Zero = 0;
    Out << Count << One << Zero << Zero << Zero;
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
    if (bWrite && (FPackageName::DoesPackageExist(ProfilePath) || FPackageName::DoesPackageExist(MeshPath)))
    {
        AddError(TEXT("Refusing to replace an existing test asset."));
        return false;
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
    FMeshDescription Scratch;
    FString Error;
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
        UObject* Outer = GetTransientPackage();
        Copy.Reset(DuplicateObject<USkeletalMesh>(Source.Get(), Outer,
            MakeUniqueObjectName(Outer, USkeletalMesh::StaticClass(), TEXT("KakudollTestMesh"))));
    }
    if (!TestTrue(TEXT("Separate copy"), Copy.IsValid() && Copy.Get() != Source.Get())) return false;
    if (!bRead && !bWrite)
    {
        Copy->ClearFlags(RF_Public | RF_Standalone);
        Copy->SetFlags(RF_Transient);
    }
    if (!bRead && !KakudollMeshBake::CommitToCopy(Copy.Get(), MoveTemp(Scratch), Profile.Get(), Error))
    {
        AddError(Error);
        return false;
    }
    USkinnedAsset* Duplicates[] = {Copy.Get()};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Duplicates);
    if (bWrite && !TestTrue(TEXT("Save both packages"), SaveNewAsset(Profile.Get()) && SaveNewAsset(Copy.Get())))
        return false;
    TestNull(TEXT("Original intact"), Source->FindMorphTarget(Name));
    const UMorphTarget* Target = Copy->FindMorphTarget(Name);
    if (!TestTrue(TEXT("LOD0 built"), Target && Target->HasDataForLOD(0))) return false;
    const auto Deltas = Target->GetMorphTargetDeltas(0);
    TestTrue(TEXT("Built deltas present"), Deltas.Num() >= Points.Num());
    for (const auto& Item : Deltas)
        TestTrue(TEXT("Built delta in cm"), Item.PositionDelta.Equals(FVector3f(0, 0, .5f)));
    FMeshDescription Again;
    TestFalse(TEXT("No collision"), KakudollMeshBake::Prepare(Copy.Get(), Profile.Get(), Again, Error));

    TStrongObjectPtr<USkeletalMeshComponent> Mesh(NewObject<USkeletalMeshComponent>());
    Mesh->SetSkeletalMesh(Copy.Get());
    TStrongObjectPtr<UKakudollComponent> Driver(NewObject<UKakudollComponent>());
    Driver->Profile = Profile.Get();
    Driver->TargetMesh = Mesh.Get();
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
    TArray<FFinalSkinVertex> Neutral;
    if (bSkin)
    {
        if (!TestNotNull(TEXT("Mesh render state"), Mesh->GetMeshObject())) return false;
        Mesh->GetCPUSkinnedVertices(Neutral, 0);
        if (!TestTrue(TEXT("Neutral skinned positions"), !Neutral.IsEmpty())) return false;
    }
    auto CheckCamera = [&](FVector Local, float Weight)
    {
        Camera->SetWorldLocation(Head.TransformPosition(Local));
        Driver->TickComponent(1.f / 60, LEVELTICK_All, &Driver->PrimaryComponentTick);
        TestTrue(TEXT("Camera override"), FMath::IsNearlyEqual(Mesh->GetMorphTarget(Name), Weight));
        TestTrue(TEXT("Visible in current frame before next bone refresh"), Mesh->MorphTargetWeights.IsValidIndex(Index) &&
            FMath::IsNearlyEqual(Mesh->MorphTargetWeights[Index], Weight));
        if (bSkin)
        {
            TArray<FFinalSkinVertex> Result;
            Mesh->GetCPUSkinnedVertices(Result, 0);
            if (!TestEqual(TEXT("Rendered vertex count"), Result.Num(), Neutral.Num())) return;
            for (int32 I = 0; I < Result.Num(); ++I)
                TestTrue(TEXT("Skinned displacement"), (Result[I].Position - Neutral[I].Position)
                    .Equals(FVector3f(0, 0, Weight * .5f), .0001f));
        }
        Mesh->RefreshBoneTransforms();
        TestTrue(TEXT("Evaluated mesh weight"), Mesh->MorphTargetWeights.IsValidIndex(Index) &&
            FMath::IsNearlyEqual(Mesh->MorphTargetWeights[Index], Weight));
    };
    CheckCamera(FVector(100, 0, 0), 1.f);
    CheckCamera(FVector(50, 50 * FMath::Sqrt(3.), 0), .5f);
    CheckCamera(FVector(-100, 0, 0), 0.f);
    CheckCamera(FVector(100, 0, 0), 1.f);
    Scene.RemoveComponent(Driver.Get());
    TestFalse(TEXT("Unregister releases override"), Mesh->GetMorphTargetCurves().Contains(Name));
    TestTrue(TEXT("Unregister removes the visible weight"), Mesh->MorphTargetWeights.IsValidIndex(Index) &&
        FMath::IsNearlyZero(Mesh->MorphTargetWeights[Index]));
    Scene.RemoveComponent(Camera.Get());
    Scene.RemoveComponent(Mesh.Get());
    return true;
}
#endif
