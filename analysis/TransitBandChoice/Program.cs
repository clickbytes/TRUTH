using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

const double CrossBandRho = 0.30;
const int Trials = 8192;
const ulong Seed = 300030UL;
var source = args.Length > 0 ? args[0] : @"D:\Git\physics\truth-run-spectra\runs\P-0020";
var output = args.Length > 1 ? args[1] : "results/P-0030-transit-band-choice.json";
var raw = Enumerable.Range(1, 4).Select(v => ReadVisit(Path.Combine(source, $"visit{v}.txt"))).ToArray();
var expectedBlob=new[]{"70a7bcc110a8582d30e6a87487cf32f441b1a0c1","ec5b7a8293ca727427e97dd3ba1293ac6f0edd76","94a89b49696c3f77a40bc3e134467516f865be53","1bc7315f77ff439670b2516dd4873801d1fc32fb"};
var hashes = Enumerable.Range(1, 4).Select(v => {
    var p=Path.Combine(source,$"visit{v}.txt");
    var bytes=File.ReadAllBytes(p); var sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    var blob=Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {bytes.Length}\0").Concat(bytes).ToArray())).ToLowerInvariant();
    if(blob!=expectedBlob[v-1]) throw new Exception($"P-0020 Git blob mismatch for visit{v}: {blob}");
    return new { file=$"visit{v}.txt", bytes=bytes.Length, git_blob_sha1=blob, expected_git_blob_sha1=expectedBlob[v-1], sha256 };
}).ToArray();

var cases = new List<object>();
var coverageAll = new List<double>();
var visitSds = new Dictionary<(double,double,string),double[]>();
foreach (var rho in new[] { 0.0, 0.4, 0.8 })
foreach (var rAs in new[] { -0.5, 0.0, 0.5 })
foreach (var arm in new[] { "repeat_3.15_3.55", "add_2.20_2.50" })
{
    var visitResults = new List<object>();
    var seVisit = new List<double>();
    for (int held=0; held<4; held++)
    {
        var m=Build(raw,rho,rAs,arm,held);
        var c=Calibrate(m,rho,rAs,arm,held);
        var classification=ClassificationRate(m,rho,rAs,arm,held);
        seVisit.Add(m.SeA);
        coverageAll.AddRange(c.Select(x=>x.Coverage));
        visitResults.Add(new { visit=held+1, followup_sigma_source=$"visit{held+1}", atmospheric_sd_ppm=m.SeA,
            posterior_amp_correlation=m.RhoAS, atmospheric_vs_stellar_classification_accuracy=classification, mixed_case_ambiguous=m.Separation<1.96,
            control_coverage=c.Select(x=>new { control=x.Name, coverage=x.Coverage, bias_ppm=x.Bias }).ToArray() });
    }
    var pooled=Build(raw,rho,rAs,arm,-1);
    var pc=Calibrate(pooled,rho,rAs,arm,-1);
    var pooledClassification=ClassificationRate(pooled,rho,rAs,arm,-1);
    coverageAll.AddRange(pc.Select(x=>x.Coverage));
    var item=new { within_band_rho=rho, atmospheric_stellar_prior_correlation=rAs, followup_choice=arm,
        matched_cost="one P-0020 visit-equivalent", visits=visitResults,
        equal_visit_pooled=new { followup_sigma_source="per-bin RMS across four visits", atmospheric_sd_ppm=pooled.SeA,
            atmospheric_stellar_posterior_correlation=pooled.RhoAS,
            atmospheric_vs_stellar_control_separation_sigma=pooled.Separation,
            atmospheric_vs_stellar_classification_accuracy=pooledClassification,
            mixed_case_ambiguous=pooled.Separation<1.96,
            control_coverage=pc.Select(x=>new {control=x.Name,coverage=x.Coverage,bias_ppm=x.Bias}).ToArray() } };
    cases.Add(item);
    visitSds[(rho,rAs,arm)]=seVisit.ToArray();
}

// Paired decision diagnostics use the same registered scenarios and visit-equivalent.
var pooledRepeat=cases.Cast<dynamic>().Where(x => (string)x.followup_choice=="repeat_3.15_3.55").ToArray();
var pooledBand=cases.Cast<dynamic>().Where(x => (string)x.followup_choice=="add_2.20_2.50").ToArray();
var paired = new List<object>();
for(int i=0;i<pooledRepeat.Length;i++)
{
    double r=(double)pooledRepeat[i].equal_visit_pooled.atmospheric_sd_ppm;
    double b=(double)pooledBand[i].equal_visit_pooled.atmospheric_sd_ppm;
    double rho=(double)pooledRepeat[i].within_band_rho, rAs=(double)pooledRepeat[i].atmospheric_stellar_prior_correlation;
    var rv=visitSds[(rho,rAs,"repeat_3.15_3.55")];var bv=visitSds[(rho,rAs,"add_2.20_2.50")];
    var dv=Enumerable.Range(0,4).Select(k=>bv[k]-rv[k]).ToArray();
    paired.Add(new { scenario=i+1, within_band_rho=rho, atmospheric_stellar_prior_correlation=rAs,
        repeat_sd_ppm=r, added_band_sd_ppm=b, delta_band_minus_repeat_ppm=b-r,
        per_visit=Enumerable.Range(0,4).Select(k=>new{visit=k+1,repeat_sd_ppm=rv[k],added_band_sd_ppm=bv[k],delta_band_minus_repeat_ppm=dv[k]}).ToArray(),
        across_four_matched_visits=new { mean_delta_ppm=dv.Average(), sample_sd_delta_ppm=Math.Sqrt(dv.Sum(x=>Math.Pow(x-dv.Average(),2))/3),min_delta_ppm=dv.Min(),max_delta_ppm=dv.Max() } });
}
bool controlsCalibrated=coverageAll.All(x=>x>=0.93 && x<=0.97);
bool bandAlwaysBetter=paired.Cast<dynamic>().All(x=>(double)x.delta_band_minus_repeat_ppm<0);
string recommendation=bandAlwaysBetter && controlsCalibrated ? "recommend_additional_band" : "conditional_no_robust_band_preference";
var result=new {
    protocol="P-0030", initial_protocol_commit="3627d4a933079c7478935eb8d82787368a33870a",
    final_covariance_and_sign_amendment_commit="870aea258ee9f4bac5e160624250b3e9f2bcfc74", final_scope_interpretation_commit="5ca97b89fcd1fdd392492cc331897603df23b6ac",
    final_classification_rule_commit="532b744",
    evidence_type="synthetic design forecast using reported per-bin errors; measured depths excluded",
    recommendation_status=recommendation, matched_visit_equivalents=1,
    interpretation="single-band information ablation; both PRISM windows are simultaneous within a P-0020 visit",
    delta_convention="SD(additional-band arm) - SD(repeat-band arm); negative favors the added-band ablation",
    fixed_cost_assumption="visit-equivalent reported-error scale; this is not a feasible choice between PRISM observing schedules",
    reproduction_command="dotnet run --project analysis/TransitBandChoice/TransitBandChoice.csproj -c Release -- ..\\truth-run-spectra\\runs\\P-0020 results/P-0030-transit-band-choice.json",
    runtime_version=Environment.Version.ToString(),
    dotnet_sdk="10.0.403",
    source_code_sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes("analysis/TransitBandChoice/Program.cs"))).ToLowerInvariant(),
    inputs=hashes, input_protocol="P-0020", input_run_reference="../truth-run-spectra/runs/P-0020", input_validation="all four files: 67 rows, finite increasing wavelength centres and finite positive errors; depth field not parsed or used",
    coverage_by_visit=raw.Select((v,i)=>new {visit=i+1,bins_1_60_1_75=v.Count(d=>d.W>=1.60&&d.W<=1.75),bins_2_20_2_50=v.Count(d=>d.W>=2.20&&d.W<=2.50),bins_3_15_3_55=v.Count(d=>d.W>=3.15&&d.W<=3.55)}).ToArray(),
    target="TRAPPIST-1 e", holdout="LHS 1140 b: sealed, not accessed",
    wavelengths_um=new {repeat_band=new[]{3.15,3.55},added_band=new[]{2.20,2.50}},
    trials=Trials, seed=Seed, within_band_rho=new[]{0.0,0.4,0.8}, cross_band_rho=CrossBandRho,
    atmosphere_stellar_prior_correlations=new[]{-0.5,0.0,0.5}, atmospheric_template="g(3.30,0.12)+0.35*g(2.35,0.08)",
    stellar_template="g(3.30,0.12)+0.90*g(2.35,0.08)", template_amplitude_controls_ppm=new[]{100,100},
    calibration_controls=new[]{"null","atmosphere_only_100ppm","stellar_only_100ppm","mixed_100_plus_100ppm"},
    classification_rule="balanced 100 ppm atmosphere-only versus 100 ppm stellar-only; equal priors; paired one-dimensional Gaussian LRT after GLS continuum projection; mixed 100+100 ppm ambiguous when separation < 1.96",
    preserved_preanalysis_failures=new[]{"unscaled constant pairwise cross-band rho=0.30 produced a non-positive-definite covariance; aborted before any score or depth read","constant cross block scaled by sqrt(nA*nB) remained non-positive-definite at rho=0.8; aborted before any score or depth read","first implementation used wrong cross-block row offset; detected at covariance factorization before any score or depth read"},
    paired_pooled_diagnostics=paired, all_registered_control_coverages_in_93_97_percent=controlsCalibrated,
    added_band_better_in_every_pooled_scenario=bandAlwaysBetter, independent_check_reference="results/P-0030-independent-check.json", scenarios=cases,
    limitations=new[]{"no future exposure ledger exists; unit cost is a visit-equivalent precision proxy","synthetic template shapes and nuisance prior are not measured TRAPPIST-1 e or stellar spectra","P-0020 reported diagonal errors are used; covariance is an assumed sensitivity axis, not measured","four visits are one host/program and not four planet replications","no inference about atmospheric composition or methane presence"}
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
File.WriteAllText(output,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine(JsonSerializer.Serialize(new{recommendation_status=recommendation,matched_visit_equivalents=1,all_pooled=paired,controlsCalibrated,bandAlwaysBetter,output}));

static List<Datum> ReadVisit(string path) {var rows=File.ReadLines(path).Skip(1).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(line=>{
    var p=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    if(p.Length<5)throw new Exception($"Malformed P-0020 row in {path}");
    return new Datum(double.Parse(p[0],System.Globalization.CultureInfo.InvariantCulture),double.Parse(p[4],System.Globalization.CultureInfo.InvariantCulture));
}).ToList();
    if(rows.Count!=67||rows.Any(d=>!double.IsFinite(d.W)||!double.IsFinite(d.E)||d.E<=0)||rows.Zip(rows.Skip(1),(a,b)=>b.W>a.W).Any(ok=>!ok))throw new Exception($"P-0020 input validation failed: {path}");
    return rows;
}
static Fit Build(List<Datum>[] visits,double rho,double priorRho,string arm,int followSource)
{
    int loR=visits[0].Count(d=>d.W<3.15), hiR=visits[0].Count(d=>d.W<=3.55);
    int loB=visits[0].Count(d=>d.W<2.20), hiB=visits[0].Count(d=>d.W<=2.50);
    // exact channels are selected independently per visit; preserve source wavelengths/errors.
    var groups=new List<(int Visit,int Band,List<Datum> Rows,bool Follow)>();
    for(int v=0;v<4;v++) for(int b=0;b<2;b++) {
        double low=b==0?3.15:2.20, high=b==0?3.55:2.50;
        groups.Add((v,b,visits[v].Where(d=>d.W>=low&&d.W<=high).ToList(),false));
    }
    int src=followSource<0?-1:followSource;
    for(int b=0;b<2;b++) if((arm=="repeat_3.15_3.55"&&b==0)||(arm=="add_2.20_2.50"&&b==1)) {
        double low=b==0?3.15:2.20, high=b==0?3.55:2.50;
        List<Datum> rows;
        if(src>=0) rows=visits[src].Where(d=>d.W>=low&&d.W<=high).ToList();
        else rows=visits[0].Where(d=>d.W>=low&&d.W<=high).Select((d,i)=>new Datum(d.W,Math.Sqrt(visits.Average(vs=>vs.Where(q=>q.W>=low&&q.W<=high).ElementAt(i).E*dummy(vs,q=>q.W>=low&&q.W<=high).ElementAt(i).E)))).ToList();
        groups.Add((4,b,rows,true));
    }
    int n=groups.Sum(g=>g.Rows.Count), p=2+2*groups.Count;
    var x=new double[n,p];var cov=new double[n,n];var offset=0;
    foreach(var g in groups) {
        double mid=(g.Rows.Min(d=>d.W)+g.Rows.Max(d=>d.W))/2, half=Math.Max(1e-10,(g.Rows.Max(d=>d.W)-g.Rows.Min(d=>d.W))/2);
        for(int i=0;i<g.Rows.Count;i++) {
            var d=g.Rows[i];x[offset+i,0]=Gauss(d.W,3.30,.12)+(g.Band==1?.35*Gauss(d.W,2.35,.08):0);
            x[offset+i,1]=Gauss(d.W,3.30,.12)+(g.Band==1?.90*Gauss(d.W,2.35,.08):0);
            x[offset+i,2+2*groups.IndexOf(g)]=1;x[offset+i,3+2*groups.IndexOf(g)]=(d.W-mid)/half;
        }
        for(int i=0;i<g.Rows.Count;i++) for(int j=0;j<g.Rows.Count;j++) cov[offset+i,offset+j]=g.Rows[i].E*g.Rows[j].E*Math.Pow(rho,Math.Abs(i-j));
        offset+=g.Rows.Count;
    }
    // Cross-band covariance within a visit, aligned as constant correlation across the registered bands.
    offset=0;
    for(int gi=0;gi<groups.Count;gi++) { var a=groups[gi]; int ao=offset; offset+=a.Rows.Count;
        if(a.Follow||a.Visit>=4)continue;
        for(int gj=gi+1;gj<groups.Count;gj++){var b=groups[gj];if(b.Follow||b.Visit!=a.Visit||b.Band==a.Band)continue;
            int bo=groups.Take(gj).Sum(g=>g.Rows.Count);
            var qa=WhitenedConstantMode(a.Rows.Count,rho); var qb=WhitenedConstantMode(b.Rows.Count,rho);
            for(int i=0;i<a.Rows.Count;i++)for(int j=0;j<b.Rows.Count;j++)cov[ao+i,bo+j]=cov[bo+j,ao+i]=CrossBandRho*a.Rows[i].E*b.Rows[j].E*qa[i]*qb[j];
        }
    }
    var inv=InverseSpd(cov);var xtw=Mul(Transpose(x),inv);var f=Mul(xtw,x);
    var h=(double[,])f.Clone();double priorVar=100*100, den=priorVar*(1-priorRho*priorRho);
    h[0,0]+=1/(priorVar*(1-priorRho*priorRho));h[1,1]+=1/(priorVar*(1-priorRho*priorRho));
    h[0,1]+=-priorRho/den;h[1,0]+=-priorRho/den;
    var post=InverseSpd(h);var mc=Mul(Mul(post,f),post);
    var postA=new double[,]{{post[0,0],post[0,1]},{post[1,0],post[1,1]}};
    var eff=InverseSpd(postA);
    eff[0,0]-=1/(priorVar*(1-priorRho*priorRho));eff[1,1]-=1/(priorVar*(1-priorRho*priorRho));
    eff[0,1]-=-priorRho/den;eff[1,0]-=-priorRho/den;
    var sep=Math.Sqrt(Math.Max(0,10000*(eff[0,0]+eff[1,1]-2*eff[0,1])));
    return new Fit(Math.Sqrt(post[0,0]),post[0,1]/Math.Sqrt(post[0,0]*post[1,1]),sep,mc,post,f,new[]{100.0,100.0});
}
static List<Cal> Calibrate(Fit fit,double rho,double rAs,string arm,int visit){
    var res=new List<Cal>();var controls=new[]{("null",0.0,0.0),("atmosphere_only_100ppm",100.0,0.0),("stellar_only_100ppm",0.0,100.0),("mixed_100_plus_100ppm",100.0,100.0)};
    var rng=new Rng(Seed+(ulong)(visit+2)*1000+(ulong)(rho*10)*10+(ulong)((rAs+0.5)*10));
    var l=Cholesky2(fit.MeanCov);foreach(var (name,a,s) in controls){int cover=0;double sum=0;double centerA=0;
        for(int k=0;k<fit.F.GetLength(0);k++)centerA+=fit.PostCov[0,k]*(fit.F[k,0]*a+fit.F[k,1]*s);
        for(int i=0;i<Trials;i++){var (z1,z2)=rng.Norm();double est=centerA+l[0,0]*z1+l[0,1]*z2;sum+=est;if(Math.Abs(est-a)<=1.96*fit.SeA)cover++;}
        res.Add(new Cal(name,(double)cover/Trials,(sum/Trials)-a));}
    return res;
}
static double ClassificationRate(Fit fit,double rho,double rAs,string arm,int visit){
    var rng=new Rng(Seed+900000UL+(ulong)(visit+2)*1000+(ulong)(rho*10)*10+(ulong)((rAs+0.5)*10));
    int correct=0;double half=fit.Separation/2;
    for(int i=0;i<Trials;i++){var (z,_)=rng.Norm();if(z<half)correct++;if(z>-half)correct++;}
    return (double)correct/(2*Trials);
}
static double Gauss(double x,double c,double w)=>Math.Exp(-.5*Math.Pow((x-c)/w,2));
static List<Datum> dummy(List<Datum> x,Func<Datum,bool> f)=>x.Where(f).ToList();
static double[,] Cholesky2(double[,] a){double[,] l=new double[2,2];l[0,0]=Math.Sqrt(a[0,0]);l[1,0]=a[1,0]/l[0,0];l[1,1]=Math.Sqrt(Math.Max(0,a[1,1]-l[1,0]*l[1,0]));return l;}
static double[] WhitenedConstantMode(int n,double rho){var r=new double[n,n];for(int i=0;i<n;i++)for(int j=0;j<n;j++)r[i,j]=Math.Pow(rho,Math.Abs(i-j));var l=CholeskyLower(r);var q=new double[n];for(int i=0;i<n;i++)for(int j=0;j<=i;j++)q[i]+=l[i,j]/Math.Sqrt(n);return q;}
static double[,] CholeskyLower(double[,] a){int n=a.GetLength(0);var l=new double[n,n];for(int i=0;i<n;i++)for(int j=0;j<=i;j++){double s=a[i,j];for(int k=0;k<j;k++)s-=l[i,k]*l[j,k];if(i==j){if(s<=1e-12)throw new Exception("within-band covariance not PD");l[i,j]=Math.Sqrt(s);}else l[i,j]=s/l[j,j];}return l;}
static double[,] Transpose(double[,] a){int r=a.GetLength(0),c=a.GetLength(1);var b=new double[c,r];for(int i=0;i<r;i++)for(int j=0;j<c;j++)b[j,i]=a[i,j];return b;}
static double[,] Mul(double[,] a,double[,] b){int r=a.GetLength(0),k=a.GetLength(1),c=b.GetLength(1);var o=new double[r,c];for(int i=0;i<r;i++)for(int t=0;t<k;t++)for(int j=0;j<c;j++)o[i,j]+=a[i,t]*b[t,j];return o;}
static double[,] InverseSpd(double[,] a){int n=a.GetLength(0);var l=new double[n,n];for(int i=0;i<n;i++)for(int j=0;j<=i;j++){double s=a[i,j];for(int k=0;k<j;k++)s-=l[i,k]*l[j,k];if(i==j){if(s<=1e-12)throw new Exception($"not SPD ({s})");l[i,j]=Math.Sqrt(s);}else l[i,j]=s/l[j,j];}var inv=new double[n,n];for(int col=0;col<n;col++){var y=new double[n];for(int i=0;i<n;i++){double s=i==col?1:0;for(int k=0;k<i;k++)s-=l[i,k]*y[k];y[i]=s/l[i,i];}var z=new double[n];for(int i=n-1;i>=0;i--){double s=y[i];for(int k=i+1;k<n;k++)s-=l[k,i]*z[k];z[i]=s/l[i,i];}for(int i=0;i<n;i++)inv[i,col]=z[i];}return inv;}
sealed class Rng {ulong s;public Rng(ulong seed){s=seed;}uint Next(){s+=0x9E3779B97F4A7C15UL;ulong z=s;z=(z^(z>>30))*0xBF58476D1CE4E5B9UL;z=(z^(z>>27))*0x94D049BB133111EBUL;return (uint)((z^(z>>31))>>32);}double U()=>((double)Next()+0.5)/4294967296.0;public (double,double) Norm(){double r=Math.Sqrt(-2*Math.Log(U())),t=2*Math.PI*U();return(r*Math.Cos(t),r*Math.Sin(t));}}
record Datum(double W,double E);
record Cal(string Name,double Coverage,double Bias);
record Fit(double SeA,double RhoAS,double Separation,double[,] MeanCov,double[,] PostCov,double[,] F,double[] Truth);
