#pragma once

#include "CoreMinimal.h"
#include "KakudollProfile.h"

struct FMeshDescription;

// 面ごとに指定された材質を、元の頂点 ID を保ったまま照合する。
struct FKakudollVertexFilter
{
    bool Select(const FMeshDescription& Mesh, const TArray<FName>& Slots, FString& Error);
    bool Contains(int32 Id) const { return Usage.IsEmpty() || (Usage[Id] & 1) != 0; }
    bool IsShared(int32 Id) const { return !Usage.IsEmpty() && Usage[Id] == 3; }

private:
    TArray<uint8> Usage;
};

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
    bool AlignMesh(const FMeshDescription& Mesh, float ToleranceCm, FString& Error,
        const FKakudollVertexFilter& Filter = {}, bool bDetectAxes = true, bool bFit = false);
    bool AddMorphs(FMeshDescription& Mesh, float ToleranceCm, FString& Error, bool bAllowExtraVertices = false,
        const FKakudollVertexFilter& Filter = {}) const;
};
