#include "KakudollMeshBake.h"
#include "KakudollTransfer.h"
#include "Animation/MorphTarget.h"
#include "Engine/SkeletalMesh.h"
#include "MeshDescription.h"
#include "Rendering/SkeletalMeshModel.h"
#include "SkinnedAssetCompiler.h"

namespace
{
void Finish(USkeletalMesh* Mesh)
{
    USkinnedAsset* Assets[] = {Mesh};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
}

// 自動削減で元の境界を越える頂点もある。補正の重みは非負で合計 1 以下なので、
// 中立と各キーの位置を含めるとキー間も収まる。既存の余白を縮めない。
bool IncludeMorphBounds(USkeletalMesh* Mesh, const FKakudollGrid& Grid, FString& Error)
{
    const FSkeletalMeshModel* Model = Mesh->GetImportedModel();
    if (!Model || Model->LODModels.Num() != Mesh->GetNumSourceModels())
    {
        Error = TEXT("再構築後の LOD 数が一致しません。");
        return false;
    }
    const FBox Previous = Mesh->GetBounds().GetBox();
    FBox Required = Previous;
    FBox Overlap(FVector::ZeroVector, FVector::ZeroVector);
    for (int32 LOD = 0; LOD < Model->LODModels.Num(); ++LOD)
    {
        TArray<FSoftSkinVertex> Vertices;
        Model->LODModels[LOD].GetVertices(Vertices);
        for (const auto& Vertex : Vertices) Required += FVector(Vertex.Position);
        // 別の文書と同じ頂点を動かす場合（LOD の簡略化で重なる場合を含む）、
        // 前の補正が最大の状態から、今回の各軸の最大差分をさらに適用できるようにする。
        TBitArray<> Moved(false, Vertices.Num());
        for (const auto& Earlier : Mesh->GetMorphTargets())
        {
            if (!Earlier || Grid.MorphNames.Contains(Earlier->GetFName()) ||
                !Earlier->GetName().StartsWith(TEXT("KD_View_")) || !Earlier->HasDataForLOD(LOD)) continue;
            for (const auto& Item : Earlier->GetMorphTargetDeltas(LOD))
                if (Item.SourceIdx < static_cast<uint32>(Vertices.Num()) && !Item.PositionDelta.IsZero())
                    Moved[Item.SourceIdx] = true;
        }
        for (const FName Name : Grid.MorphNames)
        {
            if (Name.IsNone()) continue;
            const UMorphTarget* Morph = Mesh->FindMorphTarget(Name);
            if (!Morph || !Morph->HasDataForLOD(LOD))
            {
                Error = FString::Printf(TEXT("再構築後の LOD %d に %s がありません。差分の大きさと LOD の設定を確認してください。"), LOD, *Name.ToString());
                return false;
            }
            for (const FMorphTargetDelta& Item : Morph->GetMorphTargetDeltas(LOD))
            {
                if (Item.SourceIdx >= static_cast<uint32>(Vertices.Num()) || Item.PositionDelta.ContainsNaN())
                {
                    Error = FString::Printf(TEXT("LOD %d に不正な頂点差分があります。"), LOD);
                    return false;
                }
                Required += FVector(Vertices[Item.SourceIdx].Position) + FVector(Item.PositionDelta);
                if (Moved[Item.SourceIdx]) Overlap += FVector(Item.PositionDelta);
            }
        }
    }
    Required += Previous.Max + Overlap.Max;
    Required += Previous.Min + Overlap.Min;
    Mesh->SetPositiveBoundsExtension(Mesh->GetPositiveBoundsExtension() + (Required.Max - Previous.Max));
    Mesh->SetNegativeBoundsExtension(Mesh->GetNegativeBoundsExtension() + (Previous.Min - Required.Min));
    return true;
}
}

bool KakudollMeshBake::Prepare(USkeletalMesh* Source, const UKakudollProfile* Profile,
    TArray<FMeshDescription>& Scratch, FString& Error)
{
    FKakudollTransfer Transfer;
    if (!IsValid(Source) || !IsValid(Profile) || !Profile->Grid.IsValid() || !Transfer.Read(Profile->TransferData) ||
        Transfer.Grid.MorphNames != Profile->Grid.MorphNames)
    {
        Error = TEXT("プロファイルの角度設定と、取り込んだ .kdu の Morph 名を確認してください。");
        return false;
    }
    Finish(Source);
    if (Transfer.Part != 0)
    {
        const FString Prefix = FString::Printf(TEXT("KD_View_%02d_"), Transfer.Part);
        for (const auto& Morph : Source->GetMorphTargets())
        {
            if (Morph && Morph->GetName().StartsWith(Prefix))
            {
                Error = TEXT("このパーツ番号の補正が既にあります。追加する文書には別の --part を指定してください。");
                return false;
            }
        }
    }
    for (const FName Name : Transfer.Grid.MorphNames)
    {
        if (!Name.IsNone() && Source->FindMorphTarget(Name))
        {
            Error = TEXT("同名の Morph Target が既にあります。元の Skeletal Mesh を選んでください。");
            return false;
        }
    }
    const int32 Count = Source->GetNumSourceModels();
    if (Count < 1)
    {
        Error = TEXT("LOD 0 のインポート時のデータを取得できません。");
        return false;
    }
    Scratch.Reset();
    Scratch.SetNum(Count);
    constexpr float ToleranceCm = .001f;
    for (int32 LOD = 0; LOD < Count; ++LOD)
    {
        const FSkeletalMeshLODInfo* Info = Source->GetLODInfo(LOD);
        if (Info && Source->IsReductionActive(LOD) && Info->ReductionSettings.BaseLOD < LOD)
        {
            // この LOD は下位番号の形状から再生成される。独立した編集用データは要らない。
            continue;
        }
        if (!Info || !Source->CloneMeshDescription(LOD, Scratch[LOD]))
        {
            Error = FString::Printf(TEXT("LOD %d のインポート時のデータを取得できません。"), LOD);
            return false;
        }
        FKakudollVertexFilter Filter;
        const bool bAlign = LOD == 0 && (Profile->bDetectMeshAxes || Profile->bFitMeshScaleAndOffset);
        if (!Filter.Select(Scratch[LOD], Profile->ImportedMaterialSlots, Error) ||
            (bAlign && !Transfer.AlignMesh(Scratch[LOD], ToleranceCm, Error, Filter,
                Profile->bDetectMeshAxes, Profile->bFitMeshScaleAndOffset)) ||
            !Transfer.AddMorphs(Scratch[LOD], ToleranceCm, Error, Profile->bAllowExtraVertices, Filter))
        {
            Error = FString::Printf(TEXT("LOD %d で変換できません。%s"), LOD, *Error);
            return false;
        }
    }
    return true;
}

bool KakudollMeshBake::CommitToCopy(USkeletalMesh* Copy, TArray<FMeshDescription>&& Scratch,
    const UKakudollProfile* Profile, FString& Error)
{
    if (!IsValid(Copy) || !IsValid(Profile))
    {
        Error = TEXT("複製を作成できませんでした。");
        return false;
    }
    Finish(Copy);
    if (Scratch.IsEmpty() || Scratch.Num() != Copy->GetNumSourceModels() || Scratch[0].Vertices().Num() == 0)
    {
        Error = TEXT("複製したメッシュの LOD 構成が変わりました。");
        return false;
    }
    Copy->Modify();
    Copy->PreEditChange(nullptr);
    bool bUpdated = true;
    for (int32 LOD = 0; LOD < Scratch.Num(); ++LOD)
    {
        if (Copy->IsReductionActive(LOD))
            Copy->GetLODInfo(LOD)->ReductionSettings.bRemapMorphTargets = true;
        if (Scratch[LOD].Vertices().Num() == 0) continue;
        if (!Copy->CreateMeshDescription(LOD, MoveTemp(Scratch[LOD])) || !Copy->CommitMeshDescription(LOD))
        {
            Error = FString::Printf(TEXT("複製の LOD %d を更新できませんでした。"), LOD);
            bUpdated = false;
            break;
        }
    }
    Copy->PostEditChange();
    Finish(Copy);
    return bUpdated && IncludeMorphBounds(Copy, Profile->Grid, Error);
}
