#include "KakudollLocalInput.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "KakudollComponent.h"
#include "KakudollMeshBake.h"
#include "KakudollProfileFactory.h"
#include "Animation/MorphTarget.h"
#include "AssetImportTask.h"
#include "AssetToolsModule.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "Factories/FbxFactory.h"
#include "Factories/FbxImportUI.h"
#include "Factories/FbxSkeletalMeshImportData.h"
#include "MeshDescription.h"
#include "Misc/App.h"
#include "Misc/AutomationTest.h"
#include "Misc/CommandLine.h"
#include "Misc/Paths.h"
#include "PreviewScene.h"
#include "SkeletalRenderPublic.h"
#include "SkinnedAssetCompiler.h"
#include "UObject/StrongObjectPtr.h"

namespace
{
// この試験で使うのは test_ue5.py が一時プロジェクトに置いた 2 ファイルだけ。
void ImportLocalMesh(UAssetImportTask* Task, const FString& File)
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
    Settings->SkeletalMeshImportData->bConvertScene = true;
    Settings->SkeletalMeshImportData->bConvertSceneUnit = true;
    Settings->SkeletalMeshImportData->bForceFrontXAxis = false;
    Factory->ImportUI = Settings;
    FAssetToolsModule::GetModule().Get().ImportAssetTasks({Task});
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
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local check start"));

    TStrongObjectPtr<UKakudollProfileFactory> Factory(NewObject<UKakudollProfileFactory>());
    bool bCancelled = false;
    TStrongObjectPtr<UKakudollProfile> Profile(Cast<UKakudollProfile>(Factory->FactoryCreateFile(
        UKakudollProfile::StaticClass(), GetTransientPackage(), NAME_None, RF_Transient,
        Folder / TEXT("input.kdu"), nullptr, nullptr, bCancelled)));
    if (!Test.TestTrue(TEXT("Local KDU"), Profile.IsValid() && !bCancelled)) return false;
    Profile->bAllowExtraVertices = FParse::Param(FCommandLine::Get(), TEXT("KakudollAllowExtra"));
    Profile->bDetectMeshAxes = FParse::Param(FCommandLine::Get(), TEXT("KakudollDetectAxes"));

    TStrongObjectPtr<UAssetImportTask> Task(NewObject<UAssetImportTask>());
    ImportLocalMesh(Task.Get(), File);
    USkeletalMesh* Source = nullptr;
    for (UObject* Item : Task->GetObjects())
    {
        if (USkeletalMesh* Found = Cast<USkeletalMesh>(Item))
        {
            if (!Test.TestNull(TEXT("Use one skeletal mesh per FBX"), Source)) return false;
            Source = Found;
        }
    }
    if (!Test.TestNotNull(TEXT("Imported local FBX"), Source)) return false;
    USkinnedAsset* Assets[] = {Source};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
    const int32 Before = Source->GetMorphTargets().Num();
    TArray<FMeshDescription> Scratch;
    FString Error;
    if (!KakudollMeshBake::Prepare(Source, Profile.Get(), Scratch, Error))
    {
        Test.AddError(Error);
        return false;
    }
    TStrongObjectPtr<USkeletalMesh> Copy(DuplicateObject<USkeletalMesh>(Source, GetTransientPackage(),
        MakeUniqueObjectName(GetTransientPackage(), USkeletalMesh::StaticClass())));
    if (!Test.TestTrue(TEXT("Local duplicate"), Copy.IsValid() && Copy.Get() != Source)) return false;
    Copy->ClearFlags(RF_Public | RF_Standalone);
    Copy->SetFlags(RF_Transient);
    if (!KakudollMeshBake::CommitToCopy(Copy.Get(), MoveTemp(Scratch), Profile.Get(), Error))
    {
        Test.AddError(Error);
        return false;
    }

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
        for (int32 I = 0; I < Count; ++I)
        {
            if (Current[I].SourceIdx != Previous[I].SourceIdx ||
                !Current[I].PositionDelta.Equals(Previous[I].PositionDelta, .0001f))
            {
                Test.AddError(TEXT("Existing morph vertex index or displacement changed"));
                return false;
            }
        }
        Compared += Count;
        if (Count > Most)
        {
            Most = Count;
            Expression = Old->GetFName();
        }
    }
    if (FParse::Param(FCommandLine::Get(), TEXT("KakudollVerifySkin")) &&
        !VerifyLocalSkin(Copy.Get(), Profile.Get(), Expression, Test)) return false;
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local check PASS existing=%d added=%d compared=%lld"), Before, Added, Compared);
    return true;
}
#endif
