# The photo job (Get photos ready, tiling_job/7)

MecWise's Agent page, tab **Get photos ready**, runs the photo filter and the labelling for one batch at a time
(SPEC.md, "Get photos ready"). It leaves an order in `orders/photos/` and rings a doorbell, a message on the storage
queue **`photo-orders`**. Azure then starts **`photo-job`**: the same image as the Run now jobs (`tiling-job:7`), run with
`STEP=orders`. It takes the doorbell's messages off the queue, runs the waiting orders oldest first and writes its
progress to `orders/photos/status/`, which the tab shows. The two Run now jobs, `filter-job` and `tiling-job`, stay as
they are as a fallback (on image 7 they also honour MecWise's check and make the cards' small pictures).

Same pattern as the training robot's doorbell (`BO_folder\Training\TRAIN_JOB.md`).

## Setup (Cloud Shell, Bash; once)

Upload `C:\cloud\tiling-job.zip` (tiling_job/7) to Cloud Shell first.

**A. Build version 7 and move the two Run now jobs to it**

```bash
az account set --subscription c862fc74-89c9-4bb0-a669-5152a2797ac9
rm -rf ~/tj && mkdir ~/tj && cd ~/tj && unzip -q ~/tiling-job.zip && az acr build --registry mecwiseaitraining --image tiling-job:7 . ; cd ~
az containerapp job update -n tiling-job -g MecWise-AI --image mecwiseaitraining.azurecr.io/tiling-job:7 --query properties.provisioningState -o tsv
az containerapp job update -n filter-job -g MecWise-AI --image mecwiseaitraining.azurecr.io/tiling-job:7 --query properties.provisioningState -o tsv
```
Both should end with **Succeeded**.

**B. The doorbell queue, and the job's own identity with its two permissions**

A user-assigned identity, as the training robot's: its permissions survive the job being deleted and made again.

```bash
SA=/subscriptions/5fed898f-436b-4f28-801a-9af9b2175409/resourceGroups/MecWise-AI/providers/Microsoft.Storage/storageAccounts/mwdazurestorage
az storage queue create --name photo-orders --account-name mwdazurestorage --subscription 5fed898f-436b-4f28-801a-9af9b2175409 --auth-mode key -o none
az identity create --name photo-job-id --resource-group MecWise-AI --location southeastasia -o none
ID_PID=$(az identity show -n photo-job-id -g MecWise-AI --query principalId -o tsv)
az role assignment create --assignee-object-id "$ID_PID" --assignee-principal-type ServicePrincipal --role "Storage Blob Data Contributor" --scope $SA/blobServices/default/containers/ai-training -o none
az role assignment create --assignee-object-id "$ID_PID" --assignee-principal-type ServicePrincipal --role "Storage Queue Data Contributor" --scope $SA/queueServices/default/queues/photo-orders -o none && echo "permissions OK"
```
If a role assignment is refused, the colleague who owns the storage account runs those two lines (as for the training
robot, TRAIN_JOB.md part C). Wait about 3 minutes for them to settle before part D's test.

**C. The photo job: tiling-job's settings and GPT key, started by the doorbell**

```bash
ID_RES=$(az identity show -n photo-job-id -g MecWise-AI --query id -o tsv)
ID_CLIENT=$(az identity show -n photo-job-id -g MecWise-AI --query clientId -o tsv)
ENV_ID=$(az containerapp job show -n tiling-job -g MecWise-AI --query properties.environmentId -o tsv)
ENVS=$(az containerapp job show -n tiling-job -g MecWise-AI --query "properties.template.containers[0].env[?value].join('=', [name, value])" -o tsv)
AOAI=$(az containerapp job secret list -n tiling-job -g MecWise-AI --show-values --query "[?name=='aoai-key'].value | [0]" -o tsv)
ACR_PW=$(az acr credential show -n mecwiseaitraining --query "passwords[0].value" -o tsv)
echo "settings copied: $(echo $ENVS | tr '\n' ' ') | GPT key: ${#AOAI} characters"
az containerapp job create -n photo-job -g MecWise-AI --environment "$ENV_ID" --trigger-type Event --replica-timeout 14400 --replica-retry-limit 0 --replica-completion-count 1 --parallelism 1 --min-executions 0 --max-executions 1 --polling-interval 30 --scale-rule-name doorbell --scale-rule-type azure-queue --scale-rule-metadata "accountName=mwdazurestorage" "queueName=photo-orders" "queueLength=1" --scale-rule-identity "$ID_RES" --image mecwiseaitraining.azurecr.io/tiling-job:7 --cpu 1 --memory 2Gi --registry-server mecwiseaitraining.azurecr.io --registry-username mecwiseaitraining --registry-password "$ACR_PW" --mi-user-assigned "$ID_RES" --secrets aoai-key="$AOAI" --env-vars $ENVS STEP=orders QUEUE_NAME=photo-orders AZURE_CLIENT_ID="$ID_CLIENT" AOAI_KEY=secretref:aoai-key --query properties.provisioningState -o tsv
```
It should end with **Succeeded**. The echo line shows the copied settings (STORAGE_ACCOUNT_URL, CONTAINER,
AOAI_ENDPOINT ...) and only the GPT key's length, never the key.

**D. Test:** MecWise > Labelling > + New > Agent > Get Photo Ready: a batch in `raw/PADDY/<batch>/` > Filter. Within
about a minute the tab shows "GPT is checking photo 1 of N". In the portal: photo-job > Execution history.

## Later versions and undoing

**Moved (found 1 Dec 2026):** the registry, the environment `mecwise-ai-env` and the jobs are now in subscription "5fe":
`az account set --subscription 5fed898f-436b-4f28-801a-9af9b2175409`, resource group `mecwise-ai`. The blocks in this
file still name c86 (c862fc74-...), where they were until at least 23 Nov 2026.

New image: `az acr build ... --image tiling-job:8 .`, then `az containerapp job update` for tiling-job, filter-job **and**
photo-job. To undo step 3: `az containerapp job delete -n photo-job -g MecWise-AI --yes`, and the two Run now jobs back to
`tiling-job:6`. Orders left in `orders/photos/` then do nothing.

## Version 10: several AIs (16 Nov 2026)

`tiling_job/10` asks the AIs a use case's settings name (`"ais"`, MecWise's **Which AIs draw boxes**). Gemini, Qwen and
Claude go through OpenRouter, so the two jobs that label - **photo-job** and **tiling-job** - need the company's
OpenRouter key as a secret. **filter-job** only needs the new image (the photo check stays GPT's). A use case without
`"ais"` labels exactly as before, so this can go in before any use case is switched.

Upload `C:\cloud\tiling-job-10.zip` to Cloud Shell, then:

```bash
az account set --subscription c862fc74-89c9-4bb0-a669-5152a2797ac9
rm -rf ~/tj && mkdir ~/tj && cd ~/tj && unzip -q ~/tiling-job-10.zip && az acr build --registry mecwiseaitraining --image tiling-job:10 . ; cd ~
read -rs OR_KEY     # paste the OpenRouter key (OPENROUTER_API in the .env) - it isn't shown - then press Enter
for J in photo-job tiling-job; do
  az containerapp job secret set -n $J -g MecWise-AI --secrets openrouter-key="$OR_KEY" -o none
  az containerapp job update -n $J -g MecWise-AI --image mecwiseaitraining.azurecr.io/tiling-job:10 --set-env-vars OPENROUTER_API_KEY=secretref:openrouter-key --query properties.provisioningState -o tsv
done
az containerapp job update -n filter-job -g MecWise-AI --image mecwiseaitraining.azurecr.io/tiling-job:10 --query properties.provisioningState -o tsv
unset OR_KEY
```
Each of the three lines it prints should be **Succeeded**. A label run that needs the key and has none stops with
"set OPENROUTER_API_KEY" rather than asking fewer AIs. Undo: the three jobs back to `tiling-job:9` (the secret can stay).
With three AIs a PADDY photo means about 380 calls (9 a tile), each about 20 seconds; the job asks 32 at a time
(`--ai-workers`), so roughly 5 minutes a photo - a 20-photo run well inside photo-job's 4-hour limit (the first real
run will tell; Run now's tiling-job may have a shorter limit).

## Version 11: each AI's own boxes (23 Nov 2026)

`tiling_job/11` also keeps the box each AI drew itself, inside a box's `"ais"`, so Tile Labelling's **Compare AIs** can
show where each AI drew. Nothing else changes: no new secret or setting, the same AI calls and cost, and a use case with
GPT alone labels exactly as before. Photos labelled with version 10 stay as they are (Compare AIs says there is nothing
to compare for them). It doesn't matter whether this or the MecWise files go in first.

Upload `C:\cloud\tiling-job-11.zip` to Cloud Shell, then:

```bash
az account set --subscription c862fc74-89c9-4bb0-a669-5152a2797ac9
rm -rf ~/tj && mkdir ~/tj && cd ~/tj && unzip -q ~/tiling-job-11.zip && az acr build --registry mecwiseaitraining --image tiling-job:11 . ; cd ~
for J in photo-job tiling-job filter-job; do
  az containerapp job update -n $J -g MecWise-AI --image mecwiseaitraining.azurecr.io/tiling-job:11 --query properties.provisioningState -o tsv
done
```
Each of the three lines it prints should be **Succeeded**. Undo: the same `for` loop with `tiling-job:10`.

## Version 12: Qwen 4 Max (11 Dec 2026)

`tiling_job/12` knows one more AI, `qwen/qwen4-max` (Qwen 4 Max on OpenRouter, asked like Qwen 3.8 Flash with reasoning
low), for a demo the user's boss asked for. Nothing else changes: the same secret and settings, and every use case that
doesn't name Qwen 4 Max labels exactly as with version 11. Put this in **before** MecWise offers Qwen 4 Max (a use case
that names an AI the job doesn't know stops with "update the job first").

The jobs live in subscription 5fe now (see "Moved" above). Upload `C:\cloud\tiling-job-12.zip` to Cloud Shell, then:

```bash
az account set --subscription 5fed898f-436b-4f28-801a-9af9b2175409
az containerapp job show -n tiling-job -g mecwise-ai --query "properties.template.containers[0].image" -o tsv
```
That should print `mecwiseaitraining.azurecr.io/tiling-job:11` (stop and ask if it doesn't). Then:

```bash
rm -rf ~/tj && mkdir ~/tj && cd ~/tj && unzip -q ~/tiling-job-12.zip && az acr build --registry mecwiseaitraining --image tiling-job:12 . ; cd ~
for J in photo-job tiling-job filter-job; do
  az containerapp job update -n $J -g mecwise-ai --image mecwiseaitraining.azurecr.io/tiling-job:12 --query properties.provisioningState -o tsv
done
```
Each of the three lines it prints should be **Succeeded**. Undo: the same `for` loop with `tiling-job:11`.

## Version 13: an odd answer never fails a photo (14 Dec 2026)

On 11 Dec Qwen 4 Max answered one piece with a bare list instead of `{"findings": [...]}`, and the whole demo photo
failed (`'list' object has no attribute 'get'`). `tiling_job/13` reads every answer through `label_common.as_answer`: a
list of findings is read as the findings; any other answer that is not an object fails only that AI on that tile (as a
busy or failing AI always did). Nothing else changes. `C:\cloud\tiling-job-13.zip` = version 12's zip with only
`label_common.py` and `label_import.py` changed (made from C:\AI_PAL_V6).

Upload `C:\cloud\tiling-job-13.zip` to Cloud Shell, then:

```bash
az account set --subscription 5fed898f-436b-4f28-801a-9af9b2175409
az containerapp job show -n tiling-job -g mecwise-ai --query "properties.template.containers[0].image" -o tsv
```
That should print `mecwiseaitraining.azurecr.io/tiling-job:12` (stop and ask if it doesn't). Then:

```bash
rm -rf ~/tj && mkdir ~/tj && cd ~/tj && unzip -q ~/tiling-job-13.zip && az acr build --registry mecwiseaitraining --image tiling-job:13 . ; cd ~
for J in photo-job tiling-job filter-job; do
  az containerapp job update -n $J -g mecwise-ai --image mecwiseaitraining.azurecr.io/tiling-job:13 --query properties.provisioningState -o tsv
done
```
Each of the three lines it prints should be **Succeeded**. Undo: the same `for` loop with `tiling-job:12`.

## Settings (photo-job's environment variables)

`STEP` orders; `QUEUE_NAME` photo-orders (`QUEUE_ACCOUNT_URL`, default: STORAGE_ACCOUNT_URL's .queue. address);
`STORAGE_ACCOUNT_URL`, `CONTAINER`; `AZURE_CLIENT_ID` (photo-job-id's client id); `AOAI_ENDPOINT`, `AOAI_KEY` (secret
aoai-key), `AOAI_DEPLOYMENT` as tiling-job has them; from version 10 `OPENROUTER_API_KEY` (secret openrouter-key).
