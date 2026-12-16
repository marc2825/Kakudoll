#include "KakudollLocalInput.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "KakudollComponent.h"
#include "KakudollMeshBake.h"
#include "KakudollProfileFactory.h"
#include "Animation/MorphTarget.h"
#include "Animation/Skeleton.h"
#include "AssetImportTask.h"
#include "AssetToolsModule.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "Engine/SkinnedAssetCommon.h"
#include "Factories/FbxFactory.h"
#include "Factories/FbxImportUI.h"
#include "Factories/FbxSkeletalMeshImportData.h"
#include "MeshDescription.h"
#include "Misc/App.h"
#include "Misc/AutomationTest.h"
#include "Misc/CommandLine.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#include "PreviewScene.h"
#include "Rendering/SkeletalMeshRenderData.h"
#include "Rendering/SkinWeightVertexBuffer.h"
#include "SkeletalMeshAttributes.h"
#include "SkeletalRenderPublic.h"
#include "SkinnedAssetCompiler.h"
#include "UObject/Package.h"
#include "UObject/StrongObjectPtr.h"

namespace
{
// 自動保存では FBX が新規に作ったスケルトンが残らないため、必要なアセットを後で明示保存する。
void ImportLocalMesh(UAssetImportTask* Task, const FString& File, bool bImportNormals)
{
    Task->Filename = File;
    Task->DestinationPath = TEXT("/Game/KakudollLocal");
    Task->DestinationName = TEXT("TestSource");
    Task->bSave = false;
    Task->bAutomated = true;
    Task->bAsync = false;
    Task->bReplaceExisting = false;
    UFbxFactory* Factory = NewObject<UFbxFactory>(Task);
    Task->Factory = Factory;
    Factory->SetDetectImportTypeOnImport(false);
    UFbxImportUI* Settings = NewObject<UFbxImportUI>(Task);
    Task->Options = Settings;
    Settings->bAutomatedImportShouldDetectType = false;
    Settings->bImportAsSkeletal = true;
    Settings->MeshTypeToImport = FBXIT_SkeletalMesh;
    Settings->OriginalImportType = FBXIT_SkeletalMesh;
    Settings->bCreatePhysicsAsset = false;
    Settings->bImportMaterials = false;
    Settings->bImportTextures = false;
    Settings->bImportMesh = true;
    Settings->bImportAnimations = false;
    Settings->SkeletalMeshImportData->bImportMorphTargets = true;
    if (bImportNormals) Settings->SkeletalMeshImportData->NormalImportMethod = FBXNIM_ImportNormals;
    Settings->SkeletalMeshImportData->bConvertScene = true;
    Settings->SkeletalMeshImportData->bConvertSceneUnit = true;
    Settings->SkeletalMeshImportData->bForceFrontXAxis = false;
    Factory->ImportUI = Settings;
    FAssetToolsModule::GetModule().Get().ImportAssetTasks({Task});
}

// 既知の変換結果を基準として材質を絞り、推定後の全頂点の差分と比較する。
// 全身用 FBX の元の名前や頂点はテスト出力に記録しない。
bool VerifyMaterialFit(USkeletalMesh* Source, UKakudollProfile* Profile, TArray<FMeshDescription>& Scratch,
    FAutomationTestBase& Test)
{
    FMeshDescription& Base = Scratch[0];
    FSkeletalMeshAttributes Attributes(Base);
    const auto Names = Attributes.GetPolygonGroupMaterialSlotNames();
    if (!Test.TestTrue(TEXT("Imported material names"), Names.IsValid())) return false;
    TBitArray<> Moved(false, Base.Vertices().GetArraySize());
    for (FName Name : Profile->Grid.MorphNames)
    {
        if (Name.IsNone()) continue;
        const auto Deltas = Attributes.GetVertexMorphPositionDelta(Name);
        for (FVertexID Id : Base.Vertices().GetElementIDs())
            if (!Deltas[Id].IsZero()) Moved[Id.GetValue()] = true;
    }
    for (FTriangleID Triangle : Base.Triangles().GetElementIDs())
        for (FVertexID Id : Base.GetTriangleVertices(Triangle))
            if (Moved[Id.GetValue()])
            {
                Profile->ImportedMaterialSlots.AddUnique(Names[Base.GetTrianglePolygonGroup(Triangle)]);
                break;
            }
    if (!Test.TestFalse(TEXT("Corrections reach a material"), Profile->ImportedMaterialSlots.IsEmpty())) return false;
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local selected slots=%d groups=%d"),
        Profile->ImportedMaterialSlots.Num(), Base.PolygonGroups().Num());
    Profile->bFitMeshScaleAndOffset = true;
    TArray<FMeshDescription> Fitted;
    FString Error;
    if (!KakudollMeshBake::Prepare(Source, Profile, Fitted, Error))
    {
        Test.AddError(Error);
        return false;
    }
    for (int32 LOD = 0; LOD < Scratch.Num(); ++LOD)
    {
        if (Scratch[LOD].Vertices().Num() == 0) continue;
        FSkeletalMeshAttributes Before(Scratch[LOD]), After(Fitted[LOD]);
        for (FName Name : Profile->Grid.MorphNames)
        {
            if (Name.IsNone()) continue;
            const auto A = Before.GetVertexMorphPositionDelta(Name);
            const auto B = After.GetVertexMorphPositionDelta(Name);
            for (FVertexID Id : Scratch[LOD].Vertices().GetElementIDs())
                if (!A[Id].Equals(B[Id], .0001f))
                {
                    Test.AddError(TEXT("Material fit changed the expected correction"));
                    return false;
                }
        }
    }
    Scratch = MoveTemp(Fitted);
    return true;
}

// 表情を保ったまま各キーに移動したときの増分を、実際のモーフ差分と比較する。
bool VerifyLocalSkin(USkeletalMesh* Copy, UKakudollProfile* Profile, FName Expression, FAutomationTestBase& Test)
{
    FPreviewScene Scene(FPreviewScene::ConstructionValues().SetCreateDefaultLighting(false)
        .AllowAudioPlayback(false).ShouldSimulatePhysics(false).SetTransactional(false));
    TStrongObjectPtr<USkeletalMeshComponent> Mesh(NewObject<USkeletalMeshComponent>());
    Mesh->SetSkeletalMesh(Copy);
    Mesh->SetForcedLOD(1);
    Scene.AddComponent(Mesh.Get(), FTransform::Identity);
    if (!Test.TestNotNull(TEXT("Local mesh render state"), Mesh->GetMeshObject())) return false;
    TStrongObjectPtr<UKakudollComponent> Driver(NewObject<UKakudollComponent>());
    Driver->Profile = Profile;
    Driver->TargetMesh = Mesh.Get();
    if (!Expression.IsNone()) Mesh->SetMorphTarget(Expression, .35f);
    Mesh->RefreshBoneTransforms();
    TArray<FFinalSkinVertex> Base;
    Mesh->GetCPUSkinnedVertices(Base, 0);
    if (!Test.TestTrue(TEXT("Local base skin"), !Base.IsEmpty())) return false;
    const FKakudollGrid& Grid = Profile->Grid;
    float MaximumError = 0.f;
    for (int32 K = 0; K <= Grid.MorphNames.Num(); ++K)
    {
        TArray<FVector3f> Expected;
        Expected.Init(FVector3f::ZeroVector, Base.Num());
        if (K == Grid.MorphNames.Num()) Driver->ReleaseMorphs();
        else
        {
            const double Yaw = Grid.Yaws[K % Grid.Yaws.Num()];
            const double Pitch = Grid.Pitches.IsEmpty() ? 0. : Grid.Pitches[K / Grid.Yaws.Num()];
            if (!Test.TestTrue(TEXT("Local key applied"), Driver->ApplyAngles(Yaw, Pitch))) return false;
            if (const UMorphTarget* Target = Copy->FindMorphTarget(Grid.MorphNames[K]))
            {
                if (!Test.TestTrue(TEXT("Full key weight"),
                    FMath::IsNearlyEqual(Mesh->GetMorphTarget(Grid.MorphNames[K]), 1.f))) return false;
                for (const auto& Item : Target->GetMorphTargetDeltas(0))
                {
                    if (!Test.TestTrue(TEXT("Local vertex index"), Item.SourceIdx < static_cast<uint32>(Base.Num()))) return false;
                    Expected[Item.SourceIdx] = Item.PositionDelta;
                }
            }
        }
        TArray<FFinalSkinVertex> Skinned;
        Mesh->GetCPUSkinnedVertices(Skinned, 0);
        if (!Test.TestEqual(TEXT("Local vertices"), Skinned.Num(), Base.Num())) return false;
        if (!Expression.IsNone() && !Test.TestEqual(TEXT("Local expression preserved"), Mesh->GetMorphTarget(Expression), .35f))
            return false;
        for (int32 I = 0; I < Base.Num(); ++I)
        {
            const FVector3f Error = (Skinned[I].Position - Base[I].Position) - Expected[I];
            if (Error.ContainsNaN())
            {
                Test.AddError(TEXT("Nonfinite local vertex"));
                return false;
            }
            MaximumError = FMath::Max(MaximumError, Error.GetAbsMax());
        }
    }
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local skin vertices=%d keys=%d max_error_cm=%.8f"),
        Base.Num(), Grid.MorphNames.Num(), MaximumError);
    return Test.TestTrue(TEXT("Skinned delta at each key and after release"), MaximumError <= .001f);
}
}

bool KakudollLocalInput::Verify(FAutomationTestBase& Test)
{
    const FString Folder = FPaths::ConvertRelativePathToFull(FPaths::ProjectDir() / TEXT("KakudollLocalInput"));
    const FString File = Folder / TEXT("model.fbx");
    if (!Test.TestTrue(TEXT("Use test_ue5.py with a single skeletal mesh"),
        FCString::Strcmp(FApp::GetProjectName(), TEXT("KakudollCheck")) == 0 && FPaths::FileExists(File))) return false;
    const bool bSave = FParse::Param(FCommandLine::Get(), TEXT("KakudollLocalSave"));
    const bool bRead = FParse::Param(FCommandLine::Get(), TEXT("KakudollLocalReload"));
    const bool bExtra = FParse::Param(FCommandLine::Get(), TEXT("KakudollAllowExtra"));
    const bool bAxes = FParse::Param(FCommandLine::Get(), TEXT("KakudollDetectAxes"));
    const bool bMaterials = FParse::Param(FCommandLine::Get(), TEXT("KakudollTestMaterials"));
    const bool bImportNormals = FParse::Param(FCommandLine::Get(), TEXT("KakudollImportNormals"));
    const bool bPreciseWeights = FParse::Param(FCommandLine::Get(), TEXT("KakudollPreciseWeights"));
    if (bSave || bRead)
    {
        if (!Test.TestTrue(TEXT("Disposable package test requested"), bSave != bRead &&
            FPaths::FileExists(Folder / TEXT("disposable")))) return false;
        if (bSave && !Test.TestTrue(TEXT("Empty local test project"),
            !FPaths::DirectoryExists(FPaths::ProjectContentDir() / TEXT("KakudollLocal")) &&
            !FPaths::DirectoryExists(FPaths::ProjectContentDir() / TEXT("KakudollChecks")))) return false;
    }
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local check start"));
    const FString Output = TEXT("/Game/KakudollChecks");
    const FString ProfilePath = Output / TEXT("KD_Profile");
    const FString SourcePath = Folder / TEXT("source.txt");
    const FString Kdu = Folder / TEXT("input.kdu");
    TStrongObjectPtr<UKakudollProfile> Profile;
    TStrongObjectPtr<UAssetImportTask> Task(NewObject<UAssetImportTask>());
    TStrongObjectPtr<USkeletalMesh> Imported;
    if (bRead)
    {
        Profile.Reset(LoadObject<UKakudollProfile>(nullptr, TEXT("/Game/KakudollChecks/KD_Profile.KD_Profile")));
        TArray<uint8> Input;
        if (!Test.TestTrue(TEXT("Reopened original local profile"), Profile.IsValid() &&
            FFileHelper::LoadFileToArray(Input, *Kdu) && Profile->TransferData == Input &&
            Profile->bAllowExtraVertices == bExtra && Profile->bDetectMeshAxes == bAxes &&
            Profile->bFitMeshScaleAndOffset == bMaterials && Profile->ImportedMaterialSlots.IsEmpty() == !bMaterials)) return false;
        FString Path;
        if (!Test.TestTrue(TEXT("Saved source mesh path"), FFileHelper::LoadFileToString(Path, *SourcePath) &&
            Path.StartsWith(TEXT("/Game/KakudollLocal/")) && !Path.Contains(TEXT("..")))) return false;
        Imported.Reset(LoadObject<USkeletalMesh>(nullptr, *Path));
    }
    else
    {
        TStrongObjectPtr<UKakudollProfileFactory> Factory(NewObject<UKakudollProfileFactory>());
        bool bCancelled = false;
        Profile.Reset(Cast<UKakudollProfile>(Factory->FactoryCreateFile(UKakudollProfile::StaticClass(),
            bSave ? CreatePackage(*ProfilePath) : GetTransientPackage(), bSave ? FName(TEXT("KD_Profile")) : NAME_None,
            bSave ? RF_Public | RF_Standalone | RF_Transactional : RF_Transient, Kdu, nullptr, nullptr, bCancelled)));
        if (!Test.TestTrue(TEXT("Local KDU"), Profile.IsValid() && !bCancelled)) return false;
        Profile->bAllowExtraVertices = bExtra;
        Profile->bDetectMeshAxes = bAxes;
        ImportLocalMesh(Task.Get(), File, bImportNormals);
        for (UObject* Item : Task->GetObjects())
        {
            if (USkeletalMesh* Found = Cast<USkeletalMesh>(Item))
            {
                if (!Test.TestNull(TEXT("Use one skeletal mesh per FBX"), Imported.Get())) return false;
                Imported.Reset(Found);
            }
        }
    }
    USkeletalMesh* Source = Imported.Get();
    if (!Test.TestNotNull(TEXT("Imported local FBX"), Source)) return false;
    USkinnedAsset* Assets[] = {Source};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
    if (bPreciseWeights && !bRead)
    {
        // 再読込時は編集しない。保存した設定と生成済みのバッファをそのまま検査する。
        if (!Test.TestNotNull(TEXT("Imported LOD0"), Source->GetLODInfo(0))) return false;
        Source->PreEditChange(nullptr);
        Source->GetLODInfo(0)->BuildSettings.bUseHighPrecisionSkinWeights = true;
        Source->PostEditChange();
        FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
    }
    const int32 Before = Source->GetMorphTargets().Num();
    TArray<FMeshDescription> Scratch;
    FString Error;
    if (!KakudollMeshBake::Prepare(Source, Profile.Get(), Scratch, Error))
    {
        Test.AddError(Error);
        return false;
    }
    if (bMaterials)
    {
        if (!bRead && !VerifyMaterialFit(Source, Profile.Get(), Scratch, Test)) return false;
        UE_LOG(LogTemp, Display, TEXT("Kakudoll local fitted slots=%d"), Profile->ImportedMaterialSlots.Num());
    }
    TStrongObjectPtr<USkeletalMesh> Copy;
    if (bRead) Copy.Reset(LoadObject<USkeletalMesh>(nullptr, TEXT("/Game/KakudollChecks/KD_Mesh.KD_Mesh")));
    else if (bSave) Copy.Reset(Cast<USkeletalMesh>(
        FAssetToolsModule::GetModule().Get().DuplicateAsset(TEXT("KD_Mesh"), Output, Source)));
    else
    {
        Copy.Reset(DuplicateObject<USkeletalMesh>(Source, GetTransientPackage(),
            MakeUniqueObjectName(GetTransientPackage(), USkeletalMesh::StaticClass())));
        if (Copy.IsValid())
        {
            Copy->ClearFlags(RF_Public | RF_Standalone);
            Copy->SetFlags(RF_Transient);
        }
    }
    if (!Test.TestTrue(TEXT("Local duplicate"), Copy.IsValid() && Copy.Get() != Source)) return false;
    if (!bRead && !KakudollMeshBake::CommitToCopy(Copy.Get(), MoveTemp(Scratch), Profile.Get(), Error))
    {
        Test.AddError(Error);
        return false;
    }

    USkinnedAsset* Duplicates[] = {Copy.Get()};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Duplicates);
    const FSkeletalMeshLODInfo* OriginalLOD = Source->GetLODInfo(0);
    const FSkeletalMeshLODInfo* CopyLOD = Copy->GetLODInfo(0);
    if (!Test.TestTrue(TEXT("LOD0 normal settings retained"), OriginalLOD && CopyLOD &&
        OriginalLOD->BuildSettings.bRecomputeNormals == CopyLOD->BuildSettings.bRecomputeNormals &&
        (!bImportNormals || !OriginalLOD->BuildSettings.bRecomputeNormals))) return false;
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local normals LOD0 recompute=%d"), OriginalLOD->BuildSettings.bRecomputeNormals);
    if (bPreciseWeights)
    {
        for (USkeletalMesh* Mesh : {Source, Copy.Get()})
        {
            const FSkeletalMeshRenderData* Render = Mesh->GetResourceForRendering();
            if (!Test.TestTrue(TEXT("LOD0 uses 16-bit skin weights"),
                Mesh->GetLODInfo(0)->BuildSettings.bUseHighPrecisionSkinWeights &&
                Render && Render->LODRenderData.IsValidIndex(0) &&
                Render->LODRenderData[0].GetSkinWeightVertexBuffer()->Use16BitBoneWeight())) return false;
        }
        UE_LOG(LogTemp, Display, TEXT("Kakudoll local skin weight bits=16"));
    }
    if (!Test.TestTrue(TEXT("Local skeleton retained"), Source->GetSkeleton() &&
        Copy->GetSkeleton() == Source->GetSkeleton())) return false;
    if (bSave && !Test.TestTrue(TEXT("Save local packages"), SaveNewAsset(Source->GetSkeleton()) &&
        SaveNewAsset(Source) && SaveNewAsset(Profile.Get()) && SaveNewAsset(Copy.Get()) &&
        FFileHelper::SaveStringToFile(Source->GetPathName(), *SourcePath))) return false;

    int32 Added = 0;
    for (FName Name : Profile->Grid.MorphNames)
    {
        if (Name.IsNone()) continue;
        ++Added;
        const UMorphTarget* Target = Copy->FindMorphTarget(Name);
        if (!Test.TestTrue(TEXT("New morph only in duplicate"), !Source->FindMorphTarget(Name) && Target &&
            Target->HasDataForLOD(0))) return false;
    }
    if (!Test.TestEqual(TEXT("No source changes"), Source->GetMorphTargets().Num(), Before) ||
        !Test.TestEqual(TEXT("All local morphs"), Copy->GetMorphTargets().Num(), Before + Added)) return false;
    FName Expression = NAME_None;
    int32 Most = 0;
    int64 Compared = 0;
    for (const auto& Old : Source->GetMorphTargets())
    {
        const UMorphTarget* Match = Copy->FindMorphTarget(Old->GetFName());
        const auto Previous = Old->GetMorphTargetDeltas(0);
        const int32 Count = Previous.Num();
        if (!Test.TestNotNull(TEXT("Existing morph kept"), Match)) return false;
        const auto Current = Match->GetMorphTargetDeltas(0);
        if (!Test.TestEqual(TEXT("Same number of deltas"), Current.Num(), Count)) return false;
        int32 Moved = 0;
        for (int32 I = 0; I < Count; ++I)
        {
            if (!Previous[I].PositionDelta.IsNearlyZero(.001f)) ++Moved;
            if (Current[I].SourceIdx != Previous[I].SourceIdx ||
                !Current[I].PositionDelta.Equals(Previous[I].PositionDelta, .0001f))
            {
                Test.AddError(TEXT("Existing morph vertex index or displacement changed"));
                return false;
            }
        }
        Compared += Count;
        if (Moved > Most)
        {
            Most = Moved;
            Expression = Old->GetFName();
        }
    }
    if (FParse::Param(FCommandLine::Get(), TEXT("KakudollVerifySkin")) &&
        !VerifyLocalSkin(Copy.Get(), Profile.Get(), Expression, Test)) return false;
    const FString PosePath = Folder / TEXT("pose-bone.txt");
    if (FPaths::FileExists(PosePath))
    {
        FString Bone;
        if (!Test.TestTrue(TEXT("Pose needs rendering and a valid bone name"),
            FParse::Param(FCommandLine::Get(), TEXT("KakudollVerifySkin")) &&
            FFileHelper::LoadFileToString(Bone, *PosePath) && !Bone.IsEmpty() && Bone.Len() < NAME_SIZE) ||
            !VerifyPose(Source, Copy.Get(), Profile.Get(), Expression, FName(*Bone), Test)) return false;
    }
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local check PASS existing=%d added=%d compared=%lld mode=%s"),
        Before, Added, Compared, bRead ? TEXT("reload") : bSave ? TEXT("save") : TEXT("memory"));
    return true;
}
#endif
