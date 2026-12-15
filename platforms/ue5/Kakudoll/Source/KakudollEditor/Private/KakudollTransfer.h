#pragma once

#include "CoreMinimal.h"
#include "KakudollProfile.h"

struct FMeshDescription;

struct FKakudollOffset
{
    int32 Vertex;
    FVector3f Delta;
};

// Editor 専用。元頂点とモーフの位置差分は読み込み時だけ展開する。
struct FKakudollTransfer
{
    static constexpr int32 MaximumBytes = 24 * 1024 * 1024;
    uint8 Part = 0;
    FKakudollGrid Grid;
    FVector Origin = FVector::ZeroVector;
    FQuat Rotation = FQuat::Identity;
    TArray<FVector3f> Positions;
    TArray<TArray<FKakudollOffset>> Shapes;

    bool Read(const TArray<uint8>& Bytes);
    bool DetectMeshAxes(const FMeshDescription& Mesh, float ToleranceCm, FString& Error);
    bool AddMorphs(FMeshDescription& Mesh, float ToleranceCm, FString& Error, bool bAllowExtraVertices = false) const;
};
