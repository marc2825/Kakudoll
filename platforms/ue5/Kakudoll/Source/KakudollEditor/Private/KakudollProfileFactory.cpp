#include "KakudollProfileFactory.h"
#include "KakudollTransfer.h"
#include "HAL/FileManager.h"
#include "Misc/FeedbackContext.h"
#include "Misc/Paths.h"

UKakudollProfileFactory::UKakudollProfileFactory()
{
    SupportedClass = UKakudollProfile::StaticClass();
    bEditorImport = true;
    bCreateNew = false;
    Formats.Add(TEXT("kdu;Kakudoll Profile"));
}

bool UKakudollProfileFactory::FactoryCanImport(const FString& Filename)
{
    return FPaths::GetExtension(Filename).Equals(TEXT("kdu"), ESearchCase::IgnoreCase);
}

UObject* UKakudollProfileFactory::FactoryCreateFile(UClass* InClass, UObject* InParent, FName InName,
    EObjectFlags Flags, const FString& Filename, const TCHAR* Parms, FFeedbackContext* Warn, bool& bOutOperationCanceled)
{
    bOutOperationCanceled = false;
    TUniquePtr<FArchive> File(IFileManager::Get().CreateFileReader(*Filename));
    if (!File || File->TotalSize() <= 0 || File->TotalSize() > FKakudollTransfer::MaximumBytes)
    {
        if (Warn) Warn->Logf(ELogVerbosity::Error, TEXT("Kakudoll: cannot read .kdu (24 MiB limit)."));
        return nullptr;
    }
    TArray<uint8> Data;
    Data.SetNumUninitialized(static_cast<int32>(File->TotalSize()));
    File->Serialize(Data.GetData(), Data.Num());
    FKakudollTransfer Parsed;
    if (File->IsError() || !Parsed.Read(Data))
    {
        if (Warn) Warn->Logf(ELogVerbosity::Error, TEXT("Kakudoll: invalid .kdu file."));
        return nullptr;
    }
    UKakudollProfile* Profile = NewObject<UKakudollProfile>(InParent, InClass, InName, Flags);
    Profile->Grid = MoveTemp(Parsed.Grid);
    Profile->ViewOrigin = Parsed.Origin;
    Profile->ViewRotation = Parsed.Rotation;
    Profile->TransferData = MoveTemp(Data);
    return Profile;
}
