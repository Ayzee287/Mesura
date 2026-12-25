# Inside Windows Sandbox: update-flow.ps1 with Mesura installed FOR ALL USERS (the wizard's default): Program Files, HKLM, the elevated stage in ProgramData and the updater that starts
# Mesura again with the desktop's rights. All five scenarios; then the rollback three more times with something broken on purpose, to show that the check fails when it must.
# The Sandbox has User Account Control off: no prompt appears, and every program is elevated, so neither the prompt nor the dropping of administrator rights is shown here.
$allUsersFlow = $true
. 'C:\Host\tools\sandbox\inside\update-flow.ps1'
