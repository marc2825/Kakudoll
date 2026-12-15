#include "KakudollTransfer.h"
#include "Algo/BinarySearch.h"
#include "MeshDescription.h"
#include "SkeletalMeshAttributes.h"

DEFINE_LOG_CATEGORY_STATIC(LogKakudollTransfer, Log, All);

namespace
{
FVector3f OffsetAt(const TArray<FKakudollOffset>& Items, int32 Vertex)
{
    const int32 Index = Algo::LowerBoundBy(Items, Vertex, &FKakudollOffset::Vertex);
    return Items.IsValidIndex(Index) && Items[Index].Vertex == Vertex ? Items[Index].Delta : FVector3f::ZeroVector;
}

bool Cell(const FVector3f& Value, double Scale, FIntVector& Out)
{
    const FVector P = FVector(Value) * Scale;
    if (P.ContainsNaN() || P.GetAbsMax() > 2.e9) return false;
    Out = FIntVector(FMath::FloorToInt(P.X), FMath::FloorToInt(P.Y), FMath::FloorToInt(P.Z));
    return true;
}

template<typename VectorType>
VectorType Orient(const VectorType& P, const FIntVector& Axes)
{
    auto Component = [&P](int32 Axis) { return Axis > 0 ? P[Axis - 1] : -P[-Axis - 1]; };
    return VectorType(Component(Axes.X), Component(Axes.Y), Component(Axes.Z));
}
}

bool FKakudollVertexFilter::Select(const FMeshDescription& Mesh, const TArray<FName>& Slots, FString& Error)
{
    Usage.Reset();
    if (Slots.IsEmpty()) return true;
    TSet<FName> Wanted, Found;
    for (FName Name : Slots)
    {
        if (Name.IsNone() || Wanted.Contains(Name))
        {
            Error = TEXT("指定するマテリアルスロット名に空欄や重複があります。");
            return false;
        }
        Wanted.Add(Name);
    }
    const auto Names = FSkeletalMeshConstAttributes(Mesh).GetPolygonGroupMaterialSlotNames();
    if (!Names.IsValid() || Mesh.Vertices().GetArraySize() > 1000000)
    {
        Error = TEXT("マテリアルスロットまたは頂点番号の範囲を確認してください。");
        return false;
    }
    Usage.SetNumZeroed(Mesh.Vertices().GetArraySize());
    for (FTriangleID Triangle : Mesh.Triangles().GetElementIDs())
    {
        const FName Name = Names[Mesh.GetTrianglePolygonGroup(Triangle)];
        const bool bSelected = Wanted.Contains(Name);
        if (bSelected) Found.Add(Name);
        for (FVertexID Id : Mesh.GetTriangleVertices(Triangle)) Usage[Id.GetValue()] |= bSelected ? 1 : 2;
    }
    for (FName Name : Slots)
    {
        if (!Found.Contains(Name))
        {
            Error = FString::Printf(TEXT("インポート時のスロット「%s」に対応する面がありません。"), *Name.ToString());
            return false;
        }
    }
    return true;
}

// .kdu から読み取った作業用データだけを変換する。頭の座標系とプロファイルは変えない。
bool FKakudollTransfer::AlignMesh(const FMeshDescription& Mesh, float ToleranceCm, FString& Error,
    const FKakudollVertexFilter& Filter, bool bDetectAxes, bool bFit)
{
    auto Fail = [&Error](const TCHAR* Message) { Error = Message; return false; };
    if (!FMath::IsFinite(ToleranceCm) || ToleranceCm <= 0.f || Positions.IsEmpty() ||
        Mesh.Vertices().Num() < 1 || Mesh.Vertices().Num() > 1000000)
        return Fail(TEXT("軸の判定に使うメッシュと許容差を確認してください。"));
    const double Scale = 1.0 / ToleranceCm;
    TMultiMap<FIntVector, FVector3f> Cells;
    Cells.Reserve(Mesh.Vertices().Num());
    FBox Bounds(ForceInit);
    const auto Target = Mesh.GetVertexPositions();
    for (FVertexID Id : Mesh.Vertices().GetElementIDs())
    {
        if (!Filter.Contains(Id.GetValue())) continue;
        FIntVector Key;
        if (!Cell(Target[Id], Scale, Key)) return Fail(TEXT("UE の頂点の座標が範囲外です。"));
        Cells.Add(Key, Target[Id]);
        if (bFit) Bounds += FVector(Target[Id]);
    }
    if (Cells.IsEmpty()) return Fail(TEXT("照合する頂点がありません。"));
    double Multiplier = 1.;
    auto Contains = [&](const FVector3f& P)
    {
        FIntVector Key;
        if (!Cell(P, Scale, Key)) return false;
        for (int32 X = -1; X <= 1; ++X)
        for (int32 Y = -1; Y <= 1; ++Y)
        for (int32 Z = -1; Z <= 1; ++Z)
        {
            const FIntVector Neighbor = Key + FIntVector(X, Y, Z);
            for (auto It = Cells.CreateConstKeyIterator(Neighbor); It; ++It)
                if ((P - It.Value()).GetAbsMax() <= ToleranceCm) return true;
        }
        return false;
    };

    FIntVector Found(0, 0, 0);
    FVector Translation = FVector::ZeroVector;
    auto Transform = [&Multiplier](const FVector3f& P, const FIntVector& Axes, const FVector& Offset)
    {
        return FVector3f(FVector(Orient(P, Axes)) * Multiplier + Offset);
    };
    // 余分な面が同じスロットにあると全体の境界が変わる。まず .kdu の倍率と原点で
    // すべての基準頂点が合うか調べ、不一致のときだけ境界から推定し直す。
    for (int32 Pass = 0; Pass <= (bFit ? 1 : 0) && Found.X == 0; ++Pass)
    {
        FVector Center = FVector::ZeroVector;
        if (Pass == 1)
        {
            FBox Source(ForceInit);
            for (const FVector3f& P : Positions) Source += FVector(P);
            // 一様な倍率なら最長辺の比は軸交換・符号によらない。候補は全頂点で検証する。
            if (!(Source.GetSize().GetMax() > 0.) || Bounds.GetSize().GetMax() <= 8. * ToleranceCm)
                return Fail(TEXT("倍率と原点を決められません。離れた頂点を含む範囲を選んでください。"));
            Multiplier = Bounds.GetSize().GetMax() / Source.GetSize().GetMax();
            if (!(Multiplier > 0.) || !FMath::IsFinite(Multiplier)) return Fail(TEXT("倍率を特定できません。"));
            Center = Source.GetCenter();
        }
        for (int32 X = 1; X <= 3; ++X)
        for (int32 Y = 1; Y <= 3; ++Y)
        {
            if (X == Y) continue;
            const int32 Z = 6 - X - Y;
            for (int32 Bits = 0; Bits < 8; ++Bits)
            {
                const FIntVector Axes((Bits & 1) ? -X : X, (Bits & 2) ? -Y : Y, (Bits & 4) ? -Z : Z);
                if (!bDetectAxes && Axes != FIntVector(1, 2, 3)) continue;
                const FVector Offset = Pass == 1 ? Bounds.GetCenter() - Orient(Center, Axes) * Multiplier :
                    FVector::ZeroVector;
                if (Positions.ContainsByPredicate([&](const FVector3f& P) { return !Contains(Transform(P, Axes, Offset)); })) continue;
                if (Found.X != 0)
                    return Fail(TEXT("複数の軸で一致します。Detect Mesh Axes をオフにし、--axes で軸を指定してください。"));
                Found = Axes;
                Translation = Offset;
            }
        }
    }
    if (!Found.X)
        return Fail(TEXT("頂点が一致しません。マテリアルの範囲、倍率・原点と LOD 0 の形状を確認してください。"));
    for (const auto& Shape : Shapes)
        for (const auto& Item : Shape)
        {
            const FVector3f Delta = Transform(Item.Delta, Found, FVector::ZeroVector);
            if (Delta.ContainsNaN() || Delta.IsZero()) return Fail(TEXT("変換後の差分が範囲外です。"));
        }
    for (FVector3f& P : Positions) P = Transform(P, Found, Translation);
    for (auto& Shape : Shapes)
        for (auto& Item : Shape) Item.Delta = Transform(Item.Delta, Found, FVector::ZeroVector);
    auto Label = [](int32 Axis)
    {
        return FString::Printf(TEXT("%s%c"), Axis < 0 ? TEXT("-") : TEXT(""), TEXT("xyz")[FMath::Abs(Axis) - 1]);
    };
    UE_LOG(LogKakudollTransfer, Display, TEXT(".kdu to UE mesh axes: %s,%s,%s"), *Label(Found.X), *Label(Found.Y), *Label(Found.Z));
    if (bFit) UE_LOG(LogKakudollTransfer, Display, TEXT(".kdu to UE mesh scale=%.9g offset(cm)=%.9g,%.9g,%.9g"),
        Multiplier, Translation.X, Translation.Y, Translation.Z);
    return true;
}

// 元の頂点番号は UE へのインポート時に変わり得る。全頂点を検査してから複製用の属性を作る。
bool FKakudollTransfer::AddMorphs(FMeshDescription& Mesh, float ToleranceCm, FString& Error, bool bAllowExtraVertices,
    const FKakudollVertexFilter& Filter) const
{
    auto Fail = [&Error](const TCHAR* Message) { Error = Message; return false; };
    if (!FMath::IsFinite(ToleranceCm) || ToleranceCm <= 0.f || !Grid.IsValid() ||
        Mesh.Vertices().Num() < 1 || Mesh.Vertices().Num() > 1000000 || Shapes.Num() != Grid.MorphNames.Num())
        return Fail(TEXT("許容差・メッシュ・プロファイルを確認してください。"));

    FSkeletalMeshAttributes Attributes(Mesh);
    for (const FName Name : Grid.MorphNames)
        if (!Name.IsNone() && Attributes.HasMorphTargetPositionsAttribute(Name))
            return Fail(TEXT("同名の Morph Target があります。元の Skeletal Mesh を選んでください。"));

    TMap<FIntVector, TArray<int32>> Cells;
    const double Scale = 1.0 / ToleranceCm;
    for (int32 I = 0; I < Positions.Num(); ++I)
    {
        FIntVector Key;
        if (!Cell(Positions[I], Scale, Key)) return Fail(TEXT("基準メッシュの座標または許容差が範囲外です。"));
        TArray<int32>& Bucket = Cells.FindOrAdd(Key);
        if (Bucket.Num() >= 128) return Fail(TEXT("同じ位置に頂点が集中しています。変換の倍率を確認してください。"));
        Bucket.Add(I);
    }

    TBitArray<> Matched(false, Positions.Num());
    TArray<TPair<FVertexID, int32>> Remap;
    Remap.Reserve(Mesh.Vertices().Num());
    const auto Target = Mesh.GetVertexPositions();
    for (FVertexID Id : Mesh.Vertices().GetElementIDs())
    {
        if (!Filter.Contains(Id.GetValue())) continue;
        FIntVector Key;
        const FVector3f P = Target[Id];
        if (!Cell(P, Scale, Key)) return Fail(TEXT("UE の頂点の座標が範囲外です。"));
        int32 Candidate = INDEX_NONE;
        float Nearest = TNumericLimits<float>::Max();
        TArray<int32, TInlineAllocator<4>> Nearby;
        for (int32 X = -1; X <= 1; ++X)
        for (int32 Y = -1; Y <= 1; ++Y)
        for (int32 Z = -1; Z <= 1; ++Z)
        {
            const auto* Bucket = Cells.Find(Key + FIntVector(X, Y, Z));
            if (!Bucket) continue;
            for (int32 Source : *Bucket)
            {
                const float Distance = (P - Positions[Source]).GetAbsMax();
                if (Distance > ToleranceCm) continue;
                Nearby.Add(Source);
                if (Distance < Nearest)
                {
                    Nearest = Distance;
                    Candidate = Source;
                }
            }
        }
        if (Candidate == INDEX_NONE)
        {
            if (bAllowExtraVertices) continue;
            Error = FString::Printf(TEXT("UE 頂点 %d の対応がありません。インポート時の軸・倍率・原点、対象パーツを確認してください。"), Id.GetValue());
            return false;
        }
        // 密な頂点が複数入る場合は、別の補正の候補が最近点の 4 倍より遠い場合だけ区別する。
        // 同位置の分割・結合は全キーが等しい場合に限って認める。
        for (int32 Source : Nearby)
        {
            if (Source != Candidate && Shapes.ContainsByPredicate([&](const auto& Shape)
                { return OffsetAt(Shape, Candidate) != OffsetAt(Shape, Source); }))
            {
                if ((P - Positions[Source]).GetAbsMax() <= Nearest * 4.f)
                    return Fail(TEXT("近い位置に異なる補正があり、頂点を特定できません。"));
                continue;
            }
            Matched[Source] = true;
        }
        if (Filter.IsShared(Id.GetValue()) && Shapes.ContainsByPredicate([&](const auto& Shape)
            { return !OffsetAt(Shape, Candidate).IsZero(); }))
        {
            Error = FString::Printf(TEXT("頂点 %d を対象外のスロットと共有しています。スロットを追加するか頂点を分割してください。"), Id.GetValue());
            return false;
        }
        Remap.Emplace(Id, Candidate);
    }
    if (Matched.Find(false) != INDEX_NONE) return Fail(TEXT("UE 側に対応がない基準頂点があります。"));

    for (int32 K = 0; K < Shapes.Num(); ++K)
    {
        const FName Name = Grid.MorphNames[K];
        if (Name.IsNone()) continue;
        if (!Attributes.RegisterMorphTargetAttribute(Name, false))
            return Fail(TEXT("Morph Target の属性を作成できません。"));
        auto Deltas = Attributes.GetVertexMorphPositionDelta(Name);
        for (const auto& Pair : Remap) Deltas[Pair.Key] = OffsetAt(Shapes[K], Pair.Value);
    }
    return true;
}
