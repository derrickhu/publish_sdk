#if UNITY_EDITOR
using System.IO;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.UnityLinker;

namespace Gp.PublishSdk.Editor
{
    /// <summary>
    /// 彻底防御 UnityLinker 在 WeChat/WebGL IL2CPP 构建中静默裁剪 Gp.PublishSdk.WeChat 程序集：
    /// 因 WxRuntimeDriver 依赖 SubsystemRegistration 自动注册，若业务层未直接引用其类型，
    /// UnityLinker 会跳过整个程序集及其局部 link.xml，导致真机退化为 anon 匿名登录并丢失 UnionID/GM 权限。
    /// </summary>
    public sealed class PublishSdkLinkerProcessor : IUnityLinkerProcessor
    {
        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            string tempDir = Path.Combine(Directory.GetCurrentDirectory(), "Temp");
            Directory.CreateDirectory(tempDir);
            string path = Path.Combine(tempDir, "gp_publish_sdk_link.xml");
            const string xml =
                "<linker>\n" +
                "  <assembly fullname=\"Gp.PublishSdk\" preserve=\"all\" ignoreIfMissing=\"1\"/>\n" +
                "  <assembly fullname=\"Gp.PublishSdk.WeChat\" preserve=\"all\" ignoreIfMissing=\"1\"/>\n" +
                "</linker>\n";
            File.WriteAllText(path, xml);
            return path;
        }
    }
}
#endif
