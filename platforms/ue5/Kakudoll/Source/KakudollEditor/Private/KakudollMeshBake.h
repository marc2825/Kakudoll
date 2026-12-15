#pragma once

#include "CoreMinimal.h"

class USkeletalMesh;
class UKakudollProfile;
struct FMeshDescription;

namespace KakudollMeshBake
{
    // 元メッシュや既存 Morph を変更する前に全検証を終える。
    bool Prepare(USkeletalMesh* Source, const UKakudollProfile* Profile, FMeshDescription& Scratch, FString& Error);
    bool CommitToCopy(USkeletalMesh* Copy, FMeshDescription&& Scratch, const UKakudollProfile* Profile, FString& Error);
}
