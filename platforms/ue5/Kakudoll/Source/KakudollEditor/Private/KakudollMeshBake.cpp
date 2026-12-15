#include "KakudollMeshBake.h"
#include "KakudollTransfer.h"
#include "Animation/MorphTarget.h"
#include "Engine/SkeletalMesh.h"
#include "MeshDescription.h"
#include "SkinnedAssetCompiler.h"

namespace
{
void Finish(USkeletalMesh* Mesh)
{
    USkinnedAsset* Assets[] = {Mesh};
    FSkinnedAssetCompilingManager::Get().FinishCompilation(Assets);
}
}

bool KakudollMeshBake::Prepare(USkeletalMesh* Source, const UKakudollProfile* Profile,
    FMeshDescription& Scratch, FString& Error)
{
    FKakudollTransfer Transfer;
    if (!IsValid(Source) || !IsValid(Profile) || !Transfer.Read(Profile->TransferData) ||
        Transfer.Grid.MorphNames != Profile->Grid.MorphNames)
    {
        Error = TEXT("取り込んだ .kdu の Morph 名を持つプロファイルを選んでください。");
        return false;
    }
    Finish(Source);
    for (const FName Name : Transfer.Grid.MorphNames)
    {
        if (!Name.IsNone() && Source->FindMorphTarget(Name))
        {
            Error = TEXT("同名の Morph Target が既にあります。元の Skeletal Mesh を選んでください。");
            return false;
        }
    }
    if (Source->GetNumSourceModels() < 1 || !Source->CloneMeshDescription(0, Scratch))
    {
        Error = TEXT("LOD 0 のインポート時のデータを取得できません。");
        return false;
    }
    return Transfer.AddMorphs(Scratch, .001f, Error, Profile->bAllowExtraVertices);
}

bool KakudollMeshBake::CommitToCopy(USkeletalMesh* Copy, FMeshDescription&& Scratch,
    const UKakudollProfile* Profile, FString& Error)
{
    if (!IsValid(Copy) || !IsValid(Profile))
    {
        Error = TEXT("複製を作成できませんでした。");
        return false;
    }
    Finish(Copy);
    Copy->Modify();
    Copy->PreEditChange(nullptr);
    const bool bUpdated = Copy->CreateMeshDescription(0, MoveTemp(Scratch)) && Copy->CommitMeshDescription(0);
    Copy->PostEditChange();
    Finish(Copy);
    if (!bUpdated)
    {
        Error = TEXT("複製の LOD 0 を更新できませんでした。");
        return false;
    }
    for (const FName Name : Profile->Grid.MorphNames)
    {
        if (Name.IsNone()) continue;
        const UMorphTarget* Morph = Copy->FindMorphTarget(Name);
        if (!Morph || !Morph->HasDataForLOD(0))
        {
            Error = TEXT("再構築後に Morph Target がありません。差分の大きさとインポート設定を確認してください。");
            return false;
        }
    }
    return true;
}
