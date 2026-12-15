#include "KakudollTransfer.h"
#include "Serialization/MemoryReader.h"

bool FKakudollTransfer::Read(const TArray<uint8>& Bytes)
{
    *this = FKakudollTransfer();
    if (Bytes.Num() < 16 || Bytes.Num() > MaximumBytes) return false;
    const bool bNumbered = FMemory::Memcmp(Bytes.GetData(), "KDUE0002", 8) == 0;
    if (!bNumbered && FMemory::Memcmp(Bytes.GetData(), "KDUE0001", 8) != 0) return false;
    FMemoryReader Input(Bytes, true);
    Input.Seek(8);
    int32 Count;
    uint8 YawCount, PitchCount, Linear;
    Input << Count << YawCount << PitchCount << Linear << Part;
    const int32 KeyCount = YawCount * FMath::Max(1, static_cast<int32>(PitchCount));
    if (Input.IsError() || Count < 1 || Count > 200000 || KeyCount < 1 || KeyCount > FKakudollGrid::MaxKeys ||
        PitchCount > 4 || Linear > 1 || Part > 99 || bNumbered != (Part != 0)) return false;

    Input << Grid.YawStart << Grid.YawEnd << Grid.PitchStart << Grid.PitchEnd;
    Grid.bLinear = Linear != 0;
    Grid.Yaws.SetNumZeroed(YawCount);
    Grid.Pitches.SetNumZeroed(PitchCount);
    for (double& Angle : Grid.Yaws) Input << Angle;
    for (double& Angle : Grid.Pitches) Input << Angle;
    Input << Origin.X << Origin.Y << Origin.Z << Rotation.X << Rotation.Y << Rotation.Z << Rotation.W;
    if (Input.IsError() || Origin.ContainsNaN() || Rotation.ContainsNaN() || !Rotation.IsNormalized() ||
        !FMath::IsFinite(Grid.PitchStart) || !FMath::IsFinite(Grid.PitchEnd) ||
        Count * 12 > Input.TotalSize() - Input.Tell()) return false;
    Rotation.Normalize();

    Positions.SetNumUninitialized(Count);
    for (FVector3f& Position : Positions)
    {
        Input << Position.X << Position.Y << Position.Z;
        if (Input.IsError() || Position.ContainsNaN()) return false;
    }
    Shapes.SetNum(KeyCount);
    for (int32 Key = 0; Key < KeyCount; ++Key)
    {
        int32 Entries = 0;
        Input << Entries;
        if (Input.IsError() || Entries < 0 || Entries > Count || Entries * 16 > Input.TotalSize() - Input.Tell()) return false;
        const FString Name = bNumbered ? FString::Printf(TEXT("KD_View_%02d_%02d"), Part, Key) :
            FString::Printf(TEXT("KD_View_%02d"), Key);
        Grid.MorphNames.Add(Entries > 0 ? FName(*Name) : NAME_None);
        Shapes[Key].SetNumUninitialized(Entries);
        int32 Last = -1;
        for (FKakudollOffset& Item : Shapes[Key])
        {
            Input << Item.Vertex << Item.Delta.X << Item.Delta.Y << Item.Delta.Z;
            if (Input.IsError() || Item.Vertex <= Last || Item.Vertex >= Count ||
                Item.Delta.ContainsNaN() || Item.Delta.IsZero()) return false;
            Last = Item.Vertex;
        }
    }
    return !Input.IsError() && Input.Tell() == Input.TotalSize() && Grid.IsValid();
}
