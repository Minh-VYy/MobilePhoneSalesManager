<?xml version="1.0" encoding="utf-8"?>
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
  <xsl:output method="html" indent="yes" encoding="utf-8"/>
  <xsl:decimal-format name="vi" decimal-separator="," grouping-separator="."/>

  <!-- Tham số lọc động truyền từ C# XsltArgumentList -->
  <xsl:param name="MaHang" select="''"/>
  <xsl:param name="TuKhoa" select="''"/>

  <xsl:variable name="upper" select="'ABCDEFGHIJKLMNOPQRSTUVWXYZÀÁẠẢÃÂẦẤẬẨẪĂẰẮẶẲẴÈÉẸẺẼÊỀẾỆỂỄÌÍỊỈĨÒÓỌỎÕÔỒỐỘỔỖƠỜỚỢỞỠÙÚỤỦŨƯỪỨỰỬỮỲÝỴỶỸĐ'"/>
  <xsl:variable name="lower" select="'abcdefghijklmnopqrstuvwxyzàáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ'"/>

  <xsl:template match="/">
    <xsl:variable name="brand" select="normalize-space($MaHang)"/>
    <xsl:variable name="kw" select="translate(normalize-space($TuKhoa), $upper, $lower)"/>
    <xsl:variable name="matched" select="DanhSachDienThoai/DienThoai[
      ($brand = '' or $brand = 'ALL' or MaHang = $brand)
      and ($kw = ''
           or contains(translate(TenSP, $upper, $lower), $kw)
           or contains(translate(MaSP, $upper, $lower), $kw)
           or contains(translate(TenHang, $upper, $lower), $kw)
           or contains(translate(ThongSoKyThuat/Chip, $upper, $lower), $kw))
    ]"/>

    <p class="admin-xslt-summary" style="margin:0 0 12px; font-size:13px; color:var(--text-muted);">
      Kết quả XSLT: <strong><xsl:value-of select="count($matched)"/></strong> phiên bản
      · Tổng tồn kho: <strong><xsl:value-of select="format-number(sum($matched/SoLuongTon), '#.##0', 'vi')"/></strong> máy
      <xsl:if test="$brand != '' and $brand != 'ALL'">
        · Hãng: <code><xsl:value-of select="$brand"/></code>
      </xsl:if>
      <xsl:if test="$kw != ''">
        · Từ khóa: <code><xsl:value-of select="$TuKhoa"/></code>
      </xsl:if>
    </p>

    <table class="admin-data-table admin-xslt-catalog">
      <thead>
        <tr>
          <th>STT</th>
          <th>Sản phẩm / mã phiên bản</th>
          <th>Thương hiệu</th>
          <th>Cấu hình</th>
          <th class="num">Giá bán</th>
          <th class="num">Tồn kho</th>
        </tr>
      </thead>
      <tbody>
        <xsl:for-each select="$matched">
          <tr>
            <td class="num"><xsl:value-of select="position()"/></td>
            <td>
              <div class="inventory-product">
                <img src="{HinhAnh}" alt=""/>
                <span>
                  <b><xsl:value-of select="TenSP"/></b>
                  <small><xsl:value-of select="MaSP"/></small>
                </span>
              </div>
            </td>
            <td><xsl:value-of select="TenHang"/></td>
            <td>
              <xsl:value-of select="ThongSoKyThuat/RAM"/> · <xsl:value-of select="ThongSoKyThuat/BoNhoTrong"/>
              <small><xsl:value-of select="ThongSoKyThuat/Chip"/></small>
              <small><xsl:value-of select="ThongSoKyThuat/ManHinh"/></small>
            </td>
            <td class="num"><xsl:value-of select="format-number(GiaBan, '#.##0', 'vi')"/> ₫</td>
            <td class="num"><xsl:value-of select="SoLuongTon"/></td>
          </tr>
        </xsl:for-each>
        <xsl:if test="count($matched) = 0">
          <tr><td colspan="6">Không có sản phẩm nào khớp điều kiện lọc XSLT.</td></tr>
        </xsl:if>
      </tbody>
    </table>
  </xsl:template>
</xsl:stylesheet>
