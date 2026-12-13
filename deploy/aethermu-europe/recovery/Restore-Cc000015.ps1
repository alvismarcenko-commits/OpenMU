param(
    [Parameter(Mandatory)][string]$AlphaBackup,
    [Parameter(Mandatory)][string]$ConfigurationDonor,
    [Parameter(Mandatory)][ValidateSet('a','b')][string]$Cycle
)
$ErrorActionPreference='Stop'
$container='aether-cc000015-final-recovery'
$database="cc000015_recovery_$Cycle"
function Invoke-RecoveryDocker {
    docker @args
    if($LASTEXITCODE){throw "Recovery container command failed (exit $LASTEXITCODE)"}
}
if((Invoke-RecoveryDocker inspect --format '{{index .Config.Labels "aether.task"}}' $container) -ne 'cc000015-final-recovery'){throw 'Unexpected recovery container'}
$alphaHash='0D5F13D5A3F1F418BD11320A89B85FD12BBCCC6F36C92F58882E76E2CC7331A2'
$donorHash='947AEE3AC002718EA7C330BCC2A4B69121ED41AA0FF042E3277A20FA9C3FF4E5'
if((Get-FileHash -LiteralPath $AlphaBackup).Hash -ne $alphaHash -or (Get-FileHash -LiteralPath $ConfigurationDonor).Hash -ne $donorHash){throw 'Backup digest does not match the reviewed input'}
Invoke-RecoveryDocker cp $AlphaBackup "${container}:/tmp/cc150-alpha-$Cycle.dump"
Invoke-RecoveryDocker cp $ConfigurationDonor "${container}:/tmp/cc150-donor-$Cycle.dump"
Invoke-RecoveryDocker exec $container createdb -U postgres $database
$toc=Invoke-RecoveryDocker exec $container pg_restore --list "/tmp/cc150-alpha-$Cycle.dump"
$deferred=' FK CONSTRAINT config (MonsterDefinition FK_MonsterDefinition_ItemStorage_MerchantStoreId|QuestReward FK_QuestReward_Item_ItemRewardId) '
if(@($toc -match $deferred).Count -ne 2){throw 'Unexpected archive constraints'}
$toc | ForEach-Object {if($_ -match $deferred){';'+$_}else{$_}} | docker exec -i $container sh -c "cat >/tmp/cc150-alpha-$Cycle.list"
if($LASTEXITCODE){throw 'Could not stage archive table of contents'}
Invoke-RecoveryDocker exec $container pg_restore --single-transaction --exit-on-error -U postgres -d $database -L "/tmp/cc150-alpha-$Cycle.list" "/tmp/cc150-alpha-$Cycle.dump"

$merchant=[System.Collections.Generic.HashSet[string]]::new([string[]](Invoke-RecoveryDocker exec $container psql -XAt -U postgres -d $database -c 'SELECT DISTINCT "MerchantStoreId" FROM config."MonsterDefinition" WHERE "MerchantStoreId" IS NOT NULL AND "MerchantStoreId" NOT IN (SELECT "Id" FROM data."ItemStorage");'))
$quests=[System.Collections.Generic.HashSet[string]]::new([string[]](Invoke-RecoveryDocker exec $container psql -XAt -U postgres -d $database -c 'SELECT DISTINCT "ItemRewardId" FROM config."QuestReward" WHERE "ItemRewardId" IS NOT NULL AND "ItemRewardId" NOT IN (SELECT "Id" FROM data."Item");'))
$items=[System.Collections.Generic.HashSet[string]]::new()
$blocks=@{}
$tables=@{ItemStorage='donor_storage';Item='donor_item';ItemOptionLink='donor_option';ItemItemOfItemSet='donor_item_set'}
$dump=Invoke-RecoveryDocker exec $container pg_restore --data-only -n data -t ItemStorage -t Item -t ItemOptionLink -t ItemItemOfItemSet -f - "/tmp/cc150-donor-$Cycle.dump"
$table=$null
foreach($line in $dump){
    if($line -match '^COPY data\."([^"]+)" (.*)$'){
        $table=$Matches[1]
        $blocks[$table]=[System.Collections.Generic.List[string]]::new()
        $blocks[$table].Add("COPY $($tables[$table]) $($Matches[2])")
    } elseif($line -eq '\.'){
        $table=$null
    } elseif($table){
        $blocks[$table].Add($line)
    }
}
foreach($table in $tables.Keys){if(!$blocks.ContainsKey($table)){throw "Donor is missing $table"}}
function Write-DonorSection([string]$Table) {
    $blocks[$Table][0]
    foreach($line in ($blocks[$Table] | Select-Object -Skip 1)){
        $field=$line.Split("`t")
        switch($Table){
            ItemStorage {if($merchant.Contains($field[0])){$line}}
            Item {if($quests.Contains($field[0]) -or $merchant.Contains($field[1])){[void]$items.Add($field[0]);$line}}
            ItemItemOfItemSet {if($items.Contains($field[0])){$line}}
            ItemOptionLink {if($items.Contains($field[2])){$line}}
        }
    }
    '\.'
}
& {
    'BEGIN;'
    "SET LOCAL aether.recovery_donor='$donorHash';"
    'CREATE TEMP TABLE donor_storage (LIKE data."ItemStorage" INCLUDING ALL) ON COMMIT DROP;'
    'CREATE TEMP TABLE donor_item (LIKE data."Item" INCLUDING ALL) ON COMMIT DROP;'
    'CREATE TEMP TABLE donor_option (LIKE data."ItemOptionLink" INCLUDING ALL) ON COMMIT DROP;'
    'CREATE TEMP TABLE donor_item_set (LIKE data."ItemItemOfItemSet" INCLUDING ALL) ON COMMIT DROP;'
    foreach($table in 'ItemStorage','Item','ItemItemOfItemSet','ItemOptionLink'){Write-DonorSection $table}
    Get-Content -LiteralPath "$PSScriptRoot/repair-cc000015-configuration.sql"
    'COMMIT;'
} | docker exec -i $container psql -X -U postgres -d $database -v ON_ERROR_STOP=1
if($LASTEXITCODE){throw 'Recovery transaction rolled back'}
