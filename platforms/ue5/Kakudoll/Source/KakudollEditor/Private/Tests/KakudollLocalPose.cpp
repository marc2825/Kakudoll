#include "KakudollLocalInput.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "KakudollComponent.h"
#include "AnimationRuntime.h"
#include "Animation/MorphTarget.h"
#include "Components/PoseableMeshComponent.h"
#include "Components/SkeletalMeshComponent.h"
#include "Engine/SkeletalMesh.h"
#include "Misc/AutomationTest.h"
#include "PreviewScene.h"
#include "Rendering/SkeletalMeshRenderData.h"
#include "Rendering/SkinWeightVertexBuffer.h"
#include "SkeletalRenderPublic.h"
#include "UObject/StrongObjectPtr.h"

namespace
{
// 元の頂点ウェイトで位置差分だけを変換する。平行移動は補正前後で相殺される。
bool SkinDeltas(USkeletalMeshComponent* Original, const UMorphTarget* Correction,
    TArray<FVector3f>& Expected, FAutomationTestBase& Test)
{
    TArray<FMatrix44f> Matrices;
    Original->GetCurrentRefToLocalMatrices(Matrices, 0);
    const FSkeletalMeshLODRenderData& LOD = Original->GetSkeletalMeshAsset()->GetResourceForRendering()->LODRenderData[0];
    const FSkinWeightVertexBuffer* Weights = Original->GetSkinWeightBuffer(0);
    if (!Test.TestTrue(TEXT("Pose skin data"), Weights && LOD.GetNumVertices() == static_cast<uint32>(Expected.Num())))
        return false;
    for (const FMorphTargetDelta& D : Correction->GetMorphTargetDeltas(0))
    {
        if (!Test.TestTrue(TEXT("Pose vertex index"), D.SourceIdx < LOD.GetNumVertices())) return false;
        int32 SectionIndex, Local;
        LOD.GetSectionFromVertexIndex(D.SourceIdx, SectionIndex, Local);
        if (!Test.TestTrue(TEXT("Pose section"), LOD.RenderSections.IsValidIndex(SectionIndex))) return false;
        const FSkelMeshRenderSection& Section = LOD.RenderSections[SectionIndex];
        for (int32 Influence = 0; Influence < Section.MaxBoneInfluences; ++Influence)
        {
            const uint16 Raw = Weights->GetBoneWeight(D.SourceIdx, Influence);
            if (Raw == 0) continue;
            const int32 Index = Weights->GetBoneIndex(D.SourceIdx, Influence);
            if (!Section.BoneMap.IsValidIndex(Index) || !Matrices.IsValidIndex(Section.BoneMap[Index]))
            {
                Test.AddError(TEXT("Missing posed bone"));
                return false;
            }
            const FVector3f Delta(Matrices[Section.BoneMap[Index]].TransformVector(D.PositionDelta));
            Expected[D.SourceIdx] += Delta * (static_cast<float>(Raw) / TNumericLimits<uint16>::Max());
        }
    }
    return true;
}
}

bool KakudollLocalInput::VerifyPose(USkeletalMesh* Source, USkeletalMesh* Copy, UKakudollProfile* Profile,
    FName Expression, FName Bone, FAutomationTestBase& Test)
{
    FPreviewScene Scene(FPreviewScene::ConstructionValues().SetCreateDefaultLighting(false)
        .AllowAudioPlayback(false).ShouldSimulatePhysics(false).SetTransactional(false));
    TStrongObjectPtr<UPoseableMeshComponent> Pose(NewObject<UPoseableMeshComponent>());
    Pose->SetSkinnedAssetAndUpdate(Source);
    Pose->SetForcedLOD(1);
    Scene.AddComponent(Pose.Get(), FTransform::Identity);
    if (!Test.TestTrue(TEXT("Pose bone exists"), Pose->GetBoneIndex(Bone) != INDEX_NONE)) return false;
    const FTransform Rest = Pose->GetBoneTransformByName(Bone, EBoneSpaces::ComponentSpace);
    TStrongObjectPtr<USkeletalMeshComponent> Original(NewObject<USkeletalMeshComponent>());
    TStrongObjectPtr<USkeletalMeshComponent> Edited(NewObject<USkeletalMeshComponent>());
    Original->SetSkeletalMesh(Source);
    Edited->SetSkeletalMesh(Copy);
    for (USkeletalMeshComponent* Mesh : {Original.Get(), Edited.Get()})
    {
        Mesh->SetForcedLOD(1);
        Scene.AddComponent(Mesh, FTransform::Identity);
        Mesh->SetLeaderPoseComponent(Pose.Get());
        if (!Test.TestNotNull(TEXT("Pose mesh render state"), Mesh->GetMeshObject())) return false;
    }
    TStrongObjectPtr<UKakudollComponent> Driver(NewObject<UKakudollComponent>());
    Driver->Profile = Profile;
    Driver->TargetMesh = Edited.Get();
    const FKakudollGrid& Grid = Profile->Grid;
    const int32 K = Grid.MorphNames.IndexOfByPredicate([](FName Name) { return !Name.IsNone(); });
    if (!Test.TestTrue(TEXT("Pose key"), K != INDEX_NONE)) return false;
    const UMorphTarget* Target = Copy->FindMorphTarget(Grid.MorphNames[K]);
    if (!Test.TestNotNull(TEXT("Pose morph"), Target)) return false;

    TArray<FFinalSkinVertex> RestSkin;
    float MaxBase = 0, MaxDelta = 0, MaxNormal = 0, MaxTangent = 0;
    int32 Moved = 0, Corrected = 0, ExpressionVertices = 0, ZeroBefore = 0, ZeroOn = 0;
    for (double Angle : {0., -30., 30.})
    {
        FTransform Current = Rest;
        Current.SetRotation(FQuat(FVector::UpVector, FMath::DegreesToRadians(Angle)) * Rest.GetRotation());
        Pose->SetBoneTransformByName(Bone, Current, EBoneSpaces::ComponentSpace);
        Pose->RefreshBoneTransforms();
        TArray<FFinalSkinVertex> Neutral;
        if (!Expression.IsNone())
        {
            if (Angle == 0.) Original->GetCPUSkinnedVertices(Neutral, 0);
            // この試験の姿勢元はアニメーションを評価しない UPoseableMeshComponent。
            // 通常の評価で合成される既存表情を両方のフォロワーに同じ条件で与える。
            for (USkeletalMeshComponent* Mesh : {Original.Get(), Edited.Get()})
            {
                Mesh->SetMorphTarget(Expression, .35f);
                FAnimationRuntime::AppendActiveMorphTargets(Mesh->GetSkeletalMeshAsset(),
                    Mesh->GetMorphTargetCurves(), Mesh->ActiveMorphTargets, Mesh->MorphTargetWeights);
            }
        }
        TArray<FFinalSkinVertex> Before, Off, On, Released;
        Original->GetCPUSkinnedVertices(Before, 0);
        Edited->GetCPUSkinnedVertices(Off, 0);
        if (Angle == 0.) RestSkin = Before;
        if (!Test.TestTrue(TEXT("Posed correction"), Driver->ApplyAngles(Grid.Yaws[K % Grid.Yaws.Num()],
            Grid.Pitches.IsEmpty() ? 0. : Grid.Pitches[K / Grid.Yaws.Num()]))) return false;
        Edited->GetCPUSkinnedVertices(On, 0);
        Driver->ReleaseMorphs();
        Edited->GetCPUSkinnedVertices(Released, 0);
        const int32 N = Before.Num();
        if (!Test.TestTrue(TEXT("Pose vertex count"), N > 0 && N == Off.Num() && N == On.Num() &&
            N == Released.Num() && N == RestSkin.Num() && (Neutral.IsEmpty() || Neutral.Num() == N))) return false;
        TArray<FVector3f> Expected;
        Expected.Init(FVector3f::ZeroVector, N);
        if (!SkinDeltas(Original.Get(), Target, Expected, Test)) return false;
        const int32 PreviousMoved = Moved, PreviousCorrected = Corrected;
        for (int32 I = 0; I < N; ++I)
        {
            if (Before[I].Position.ContainsNaN() || Off[I].Position.ContainsNaN() || On[I].Position.ContainsNaN() ||
                Released[I].Position.ContainsNaN() || Expected[I].ContainsNaN())
            {
                Test.AddError(TEXT("Nonfinite posed vertex"));
                return false;
            }
            if (!Neutral.IsEmpty() && !Before[I].Position.Equals(Neutral[I].Position, .00001f)) ++ExpressionVertices;
            if (!Before[I].Position.Equals(RestSkin[I].Position, .001f)) ++Moved;
            if (!On[I].Position.Equals(Off[I].Position, .00001f)) ++Corrected;
            if (Before[I].TangentZ.ToFVector3f().IsNearlyZero(.01f)) ++ZeroBefore;
            if (On[I].TangentZ.ToFVector3f().IsNearlyZero(.01f)) ++ZeroOn;
            for (const FFinalSkinVertex* V : {&Off[I], &Released[I]})
            {
                MaxBase = FMath::Max(MaxBase, (V->Position - Before[I].Position).GetAbsMax());
                MaxNormal = FMath::Max(MaxNormal, (V->TangentZ.ToFVector3f() - Before[I].TangentZ.ToFVector3f()).GetAbsMax());
                MaxTangent = FMath::Max(MaxTangent, (V->TangentX.ToFVector3f() - Before[I].TangentX.ToFVector3f()).GetAbsMax());
            }
            MaxDelta = FMath::Max(MaxDelta, (On[I].Position - Before[I].Position - Expected[I]).GetAbsMax());
        }
        if (!Test.TestTrue(TEXT("Bone moves vertices in each rotated pose"), Angle == 0. || Moved > PreviousMoved) ||
            !Test.TestTrue(TEXT("Correction moves vertices in each pose"), Corrected > PreviousCorrected)) return false;
    }
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local pose samples=3 vertices=%d moved=%d corrected=%d expression=%d zero_normals=%d/%d"),
        RestSkin.Num(), Moved, Corrected, ExpressionVertices, ZeroBefore, ZeroOn);
    UE_LOG(LogTemp, Display, TEXT("Kakudoll local pose error base_cm=%.8f delta_cm=%.8f normal=%.6f tangent=%.6f"),
        MaxBase, MaxDelta, MaxNormal, MaxTangent);
    return Test.TestTrue(TEXT("Existing expression moves vertices"), Expression.IsNone() || ExpressionVertices > 0) &&
        Test.TestTrue(TEXT("Posed source, correction and release"), MaxBase <= .001f && MaxDelta <= .001f) &&
        Test.TestTrue(TEXT("Original normals and tangents after release"), MaxNormal == 0.f && MaxTangent == 0.f);
}
#endif
