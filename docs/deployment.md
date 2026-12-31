# Deployment

How to create Snipr in Azure, release a version, go back to an older one, and delete everything. **None of this has been done yet**, so expect to correct this page the first time. The reasons are in [ADR 0012](adr/0012-infrastructure.md) and [ADR 0008](adr/0008-platform-and-delivery.md).

Creating the platform costs money from the first hour: about $88 to $167 a month at low traffic.

## Once: create the platform

By hand, with the owner's own login, because it hands out roles. GitHub must not be able to do that.

1. Check the login. The profile must be `.azure-personal` and the subscription `Personal-Dev`:

   ```powershell
   $env:AZURE_CONFIG_DIR; az account show --query name
   ```

2. See what would be created, then replace `what-if` with `create`. The start of the budget is the first day of this month:

   ```powershell
   az deployment sub what-if --name platform --location swedencentral --template-file infra/main.bicep --parameters budgetAmount=<amount> budgetEmail=<address> budgetStart=<yyyy-MM-01>
   ```

3. Check the `production` environment in the repository settings on GitHub, under Environments. It exists since 2026-12-31. Azure trusts every job that uses it, so it must still:
   - require the owner's approval, with no bypass for administrators
   - allow only the branch `main`

   If it was deleted, create it again **before the first release**: GitHub creates a missing one without any protection.

4. Give the environment three secrets. They are identifiers, not passwords, but as secrets they stay out of the public logs:

   | Secret | Value |
   |---|---|
   | `AZURE_CLIENT_ID` | `az deployment sub show --name platform --query properties.outputs.releaseClientId.value --output tsv` |
   | `AZURE_TENANT_ID` | `az account show --query tenantId --output tsv` |
   | `AZURE_SUBSCRIPTION_ID` | `az account show --query id --output tsv` |

## Every release

Start the **Deploy** workflow on GitHub and approve it. It takes about 20 minutes:

1. Build the images and push them with the commit hash as their tag.
2. Deploy. Links and the worker switch as soon as the new version is ready. The new redirect service runs, but gets no traffic.
3. Follow a new link through the new redirect service, at its own address.
4. Send it 10% of the redirects, and some requests of our own, for at least 8 minutes. More than 1% failures, or no measurements, stops the release.
5. Send it everything, and run the end-to-end test in a browser.
6. Stop the old version.

If the deployment or a later step fails, or you cancel it, the old redirect service gets all traffic back and the new one stops. The same commit can be tried again. **Links and the worker do not go back by themselves**: release the previous commit for that.

For a few minutes, two versions use the same data. A change to stored data must therefore work with the version before it.

## Go back

Start the same workflow with the full hash of an older commit on `main`. It must be one that contains `infra/give-traffic.sh`.

To move only the redirects, and faster, start the old revision again and give it the traffic:

```powershell
az containerapp revision list --name redirect --resource-group snipr --all --output table
az containerapp revision activate --name redirect --resource-group snipr --revision <old>
az containerapp ingress traffic set --name redirect --resource-group snipr --revision-weight <old>=100 <new>=0
```

## Delete everything

```powershell
az group delete --name snipr
```

```powershell
az consumption budget delete --budget-name snipr
```

The budget belongs to the subscription, so deleting the group leaves it. Keep it only if you create the platform again with the same `budgetStart`, which cannot be changed.

Then check in the portal that the groups Azure created, with names starting with `ME_` and `MA_`, are gone too.
