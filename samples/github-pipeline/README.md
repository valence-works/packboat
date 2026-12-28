# Deploy from GitHub

Every push to `main` packs a feature, builds an image with it, and deploys the application. [`deploy.cs`](deploy.cs) does the work in one file of C#, and [`deploy.yml`](deploy.yml) runs it.

1. **Make the project and the application in Packboat**, and deploy them once. After that, everything goes by itself. Secrets that you gave then stay.
2. **Make a key** that builds only this project and deploys only to this environment:

   ```sh
   sudo packboat key create --name webshop-pipeline --project webshop-api --environment demo \
     --permission projects:read --permission images:build --permission images:publish \
     --permission applications:read --permission applications:edit --permission applications:deploy
   ```

   It can also change other applications of your organization and deploy those to Demo, because [an application has no limit of its own](../../docs/public-api.md#limit-a-key).

3. **Save the key in GitHub** as the secret `PACKBOAT_KEY` of your repository.
4. **Copy the two files** to `.github/workflows/deploy.yml` and `.github/packboat/deploy.cs`. Change the names at the top of the first one, and the version of the client in the second one.

The log shows the image, the packages that changed along with yours, and the address where it runs. When a build or a deployment fails, it shows why. After a failed deployment, Packboat brings back the version that ran before. If Azure refuses that too, the log says so: solve what it names and deploy again.

**GitHub has to reach your Packboat.** If it is on a private network, use a [runner of your own](https://docs.github.com/actions/how-tos/manage-runners/self-hosted-runners) in that network.

[More about the API and the client](../../docs/public-api.md)
