#!/bin/sh
# Writes src/Modules/<Module>/Hosted/SelfUpdate.cs from tools/hosted-selfupdate.template.cs.
# Run from the repository root after changing the template.
set -e
gen() {
    mkdir -p "src/Modules/$1/Hosted"
    sed -e "s|__NS__|$2|g" -e "s|__NAME__|$3|g" -e "s|__REPO__|$4|g" -e "s|__ASSET__|$5|g" \
        tools/hosted-selfupdate.template.cs > "src/Modules/$1/Hosted/SelfUpdate.cs"
}
gen NbtEvo NbtCompanion "NBT Companion" deathwalker80/nbt-companion NBT-Companion.exe
gen NbtClassic NbtClassic "NBT Companion Classic" deathwalker80/nbt-companion-classic NBT-Companion-Classic.exe
gen Entry EntryPlus "Entry Plus" deathwalker80/entry-plus Entry-Plus.exe
gen Mgu MguPlus "MGU Plus" deathwalker80/mgu-plus MGU-Plus.exe
