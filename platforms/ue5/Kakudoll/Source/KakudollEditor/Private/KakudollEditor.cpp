#include "Modules/ModuleManager.h"
#include "KakudollMeshBake.h"
#include "KakudollProfile.h"
#include "AssetToolsModule.h"
#include "ContentBrowserModule.h"
#include "Engine/SkeletalMesh.h"
#include "IContentBrowserSingleton.h"
#include "MeshDescription.h"
#include "Misc/MessageDialog.h"
#include "Misc/PackageName.h"
#include "ToolMenus.h"

namespace
{
void BakeSelection()
{
    auto& Browser = FModuleManager::LoadModuleChecked<FContentBrowserModule>("ContentBrowser").Get();
    TArray<FAssetData> Items;
    Browser.GetSelectedAssets(Items);
    UKakudollProfile* Profile = nullptr;
    USkeletalMesh* Mesh = nullptr;
    if (Items.Num() == 2)
    {
        for (const FAssetData& Data : Items)
        {
            if (Data.IsInstanceOf<USkeletalMesh>()) Mesh = Cast<USkeletalMesh>(Data.GetAsset());
            if (Data.IsInstanceOf<UKakudollProfile>()) Profile = Cast<UKakudollProfile>(Data.GetAsset());
        }
    }
    if (!Profile || !Mesh)
    {
        FMessageDialog::Open(EAppMsgType::Ok,
            NSLOCTEXT("Kakudoll", "Select", "Content Browser で Kakudoll Profile と Skeletal Mesh を 1 つずつ選んでください。"));
        return;
    }

    TArray<FMeshDescription> Scratch;
    FString Error;
    if (!KakudollMeshBake::Prepare(Mesh, Profile, Scratch, Error))
    {
        FMessageDialog::Open(EAppMsgType::Ok, FText::FromString(Error));
        return;
    }
    const FString Folder = FPackageName::GetLongPackagePath(Profile->GetOutermost()->GetName());
    FString PackageName, AssetName;
    IAssetTools& Tools = FAssetToolsModule::GetModule().Get();
    Tools.CreateUniqueAssetName(Folder / Mesh->GetName(), TEXT("_Kakudoll"), PackageName, AssetName);
    USkeletalMesh* Copy = Cast<USkeletalMesh>(Tools.DuplicateAsset(AssetName, Folder, Mesh));
    if (!Copy || Copy == Mesh)
    {
        FMessageDialog::Open(EAppMsgType::Ok, NSLOCTEXT("Kakudoll", "CopyFailed", "複製を作成できませんでした。"));
        return;
    }
    if (!KakudollMeshBake::CommitToCopy(Copy, MoveTemp(Scratch), Profile, Error))
    {
        FMessageDialog::Open(EAppMsgType::Ok, FText::FromString(Error + TEXT(" 複製を保存せずに確認してください。")));
        return;
    }
    Browser.SyncBrowserToAssets(TArray<UObject*>{Copy});
}
}

class FKakudollEditorModule final : public IModuleInterface
{
public:
    virtual void StartupModule() override
    {
        UToolMenus::RegisterStartupCallback(FSimpleMulticastDelegate::FDelegate::CreateRaw(this, &FKakudollEditorModule::AddMenu));
    }

    virtual void ShutdownModule() override
    {
        UToolMenus::UnRegisterStartupCallback(this);
        UToolMenus::UnregisterOwner(this);
    }

private:
    void AddMenu()
    {
        FToolMenuOwnerScoped Owner(this);
        UToolMenu* Menu = UToolMenus::Get()->ExtendMenu("LevelEditor.MainMenu.Tools");
        Menu->FindOrAddSection("Kakudoll").AddMenuEntry(
            "KakudollBake", NSLOCTEXT("Kakudoll", "Bake", "Kakudoll - Create Morph Mesh"),
            NSLOCTEXT("Kakudoll", "BakeHelp", "選択した Skeletal Mesh の複製の各 LOD にプロファイルの位置差分を追加します。"),
            FSlateIcon(), FUIAction(FExecuteAction::CreateStatic(&BakeSelection)));
    }
};

IMPLEMENT_MODULE(FKakudollEditorModule, KakudollEditor)
