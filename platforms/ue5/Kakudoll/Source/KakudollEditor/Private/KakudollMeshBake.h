#pragma once

#include "CoreMinimal.h"

class USkeletalMesh;
class UKakudollProfile;
struct FMeshDescription;

namespace KakudollMeshBake
{
    // 元メッシュや既存 Morph を変更する前に全検証を終える。
    // 自動生成 LOD は空のままにして、複製側で UE に再生成させる。
    bool Prepare(USkeletalMesh* Source, const UKakudollProfile* Profile, TArray<FMeshDescription>& Scratch, FString& Error);
    bool CommitToCopy(USkeletalMesh* Copy, TArray<FMeshDescription>&& Scratch, const UKakudollProfile* Profile, FString& Error);
}
